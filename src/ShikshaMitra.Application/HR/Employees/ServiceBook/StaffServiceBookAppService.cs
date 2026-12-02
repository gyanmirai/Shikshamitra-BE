using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees.Documents;
using ShikshaMitra.Library.Clearance;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View)]
public class StaffServiceBookAppService(
	IEmployeeAuthorizationService authorization,
	IEmployeeRepository employees,
	IRepository<StaffServiceBookEntry, Guid> entries,
	IRepository<StaffDocumentVersion, Guid> versions,
	EmployeeDocumentManager documents,
	EmployeeDocumentReadService documentReader,
	IStaffServiceBookWriteLock writeLock,
	LibraryStaffClearanceReader library,
	IConfiguration configuration,
	IUserScopeService userScope,
	HrEmployeeScopeQueryService scopedEmployees,
	StaffServiceBookEvidencePolicy evidencePolicy)
	: ApplicationService, IStaffServiceBookAppService
{
	public const int MaxReportEntries = 500;
	private static readonly TimeZoneInfo InstitutionTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

	private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Clock.Now.ToUniversalTime(),
		InstitutionTimeZone));

	public async Task<StaffServiceBookDto> GetBookAsync(Guid employeeId, int offset = 0)
	{
		var tenantId = await RequireAccessAsync(employeeId);
		var employee = await employees.GetAsync(employeeId);
		var query = await ScopedEntriesAsync(tenantId, employeeId);
		var ordered = query.OrderByDescending(x => x.EffectiveDate.HasValue).ThenBy(x => x.EffectiveDate)
			.ThenBy(x => x.RecordedAt).ThenBy(x => x.Id);
		var page = await AsyncExecuter.ToListAsync(ordered.Skip(offset).Take(MaxReportEntries + 1));
		var current = await AsyncExecuter.ToListAsync(CurrentDecisions(query));
		var pageIds = page.Select(x => x.Id).ToArray();
		var versionIds = page.Where(x => x.DocumentVersionId.HasValue).Select(x => x.DocumentVersionId!.Value).Distinct().ToArray();
		var availableVersions = await AsyncExecuter.ToListAsync((await AllowedVersionsAsync(tenantId, employeeId))
			.Where(x => versionIds.Contains(x.Id)));
		var evidence = availableVersions.ToDictionary(x => x.Id, x => x.FileName);
		var supersededIds = (await AsyncExecuter.ToListAsync(query.Where(x => x.CorrectsEntryId.HasValue &&
			pageIds.Contains(x.CorrectsEntryId.Value)).Select(x => x.CorrectsEntryId!.Value))).ToHashSet();

		return new StaffServiceBookDto(string.Join(' ', new[] { employee.FirstName, employee.LastName }
				.Where(x => !string.IsNullOrWhiteSpace(x))), employee.EmployeeCode,
			employee.EmployeeStatusType?.ToString(), employee.StatusEffectiveDate, GetProbationDueDate(current),
			current.FirstOrDefault(x => x.Type == StaffServiceEventType.Exit)?.EffectiveDate, Today,
			page.Take(MaxReportEntries).Select(x => ToDto(x, supersededIds.Contains(x.Id),
				x.DocumentVersionId is Guid id ? evidence.GetValueOrDefault(id) : null)).ToList(),
			page.Count > MaxReportEntries);
	}

	[DisableAuditing]
	[UnitOfWork(isTransactional: true)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	public async Task<StaffServiceEventDto> RecordAsync(Guid employeeId, RecordStaffServiceEventRequest input)
	{
		var tenantId = RequireTenant();
		await writeLock.AcquireAsync(tenantId, employeeId);
		await RequireAccessAsync(employeeId);
		await authorization.CheckEmployeeScopedPermissionAsync(employeeId,
			ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit);
		if (string.Equals(configuration[$"StaffServiceBook:Schools:{tenantId:D}:WritesEnabled"], "false",
			StringComparison.OrdinalIgnoreCase))
			throw new UserFriendlyException("Service book recording is paused for this school.");
		var query = await ScopedEntriesAsync(tenantId, employeeId);
		var prior = await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.Id == input.RequestId));
		if (prior != null)
			return ToDto(prior, await AsyncExecuter.AnyAsync(query.Where(x => x.CorrectsEntryId == prior.Id)));

		Validate(input);
		StaffServiceBookEntry? original = null;
		if (input.CorrectsEntryId is Guid originalId)
		{
			original = await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.Id == originalId));
			if (original == null || original.Type != input.Type || original.Historical != input.Historical ||
				original.HistoricalPeriodStart != input.HistoricalPeriodStart ||
				await AsyncExecuter.AnyAsync(query.Where(x => x.CorrectsEntryId == originalId)))
				throw new UserFriendlyException("Choose the latest version of this service milestone to correct.");
		}
		else if (!input.Historical && input.Type is StaffServiceEventType.Appointment or
			StaffServiceEventType.Confirmation or StaffServiceEventType.Exit &&
			await AsyncExecuter.AnyAsync(query.Where(x => !x.Historical && x.Type == input.Type)))
		{
			throw new UserFriendlyException("This decision is already recorded. Use a correction if it needs to change.");
		}

		if (!input.Historical && input.Type == StaffServiceEventType.ProbationExtension &&
			await AsyncExecuter.AnyAsync(CurrentDecisions(query)
				.Where(x => x.Type == StaffServiceEventType.Confirmation || x.Type == StaffServiceEventType.Exit)))
			throw new UserFriendlyException("This probation is closed. Record a historical milestone or correct the original decision.");

		var evidenceVersionId = input.DocumentId.HasValue || input.DocumentVersionId.HasValue
			? await ResolveEvidenceAsync(tenantId, employeeId, input) : original?.DocumentVersionId;
		if (input.Type == StaffServiceEventType.DocumentIssued && evidenceVersionId == null &&
			string.IsNullOrWhiteSpace(input.PaperReference))
			throw new UserFriendlyException("Select the issued letter or record its signed paper reference.");
		var entry = new StaffServiceBookEntry(input.RequestId, tenantId, employeeId, input.Type,
			input.EffectiveDate, input.DecisionDate, input.ProbationEndDate, input.HistoricalPeriodStart,
			input.Historical, input.Authority.Trim(), input.Summary.Trim(), Clean(input.PaperReference),
			evidenceVersionId, input.CorrectsEntryId, Clean(input.CorrectionReason), CurrentUser.Id!.Value, Clock.Now,
			new StaffServiceTerms(input.JoiningDate, Clean(input.EmploymentBasis), Clean(input.RoleOrPosting), input.NoticeDays));
		await entries.InsertAsync(entry);
		return ToDto(entry, false);
	}

	public async Task<IReadOnlyList<StaffDocumentVersionDto>> GetVersionsAsync(Guid employeeId, Guid documentId)
	{
		var tenantId = await RequireAccessAsync(employeeId);
		var current = await documents.GetDocumentAsync(employeeId, documentId);
		if (!evidencePolicy.IsAllowed(tenantId, current.DocumentNameId))
			throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
		var history = await AsyncExecuter.ToListAsync((await AllowedVersionsAsync(tenantId, employeeId))
			.Where(x => x.DocumentId == documentId).OrderByDescending(x => x.RecordedAt).ThenByDescending(x => x.Id)
			.Take(MaxReportEntries));
		return history.Select(x => new StaffDocumentVersionDto(x.Id, x.FileName, x.RecordedAt,
			x.Id == current.CurrentVersionId)).ToList();
	}

	public async Task<IReadOnlyList<StaffServiceDocumentDto>> GetDocumentsAsync(Guid employeeId)
	{
		var tenantId = await RequireAccessAsync(employeeId);
		var employee = await employees.GetAsync(employeeId);
		var allowed = evidencePolicy.GetAllowedSettings(tenantId);
		return employee.Documents.Where(x => x.TenantId == tenantId && x.DocumentNameId.HasValue &&
			allowed.Contains(x.DocumentNameId.Value))
			.OrderByDescending(x => x.CreationTime).ThenBy(x => x.Id).Take(MaxReportEntries)
			.Select(x => new StaffServiceDocumentDto(x.Id, x.DocumentName)).ToList();
	}

	public async Task<DocumentDto> DownloadEvidenceAsync(Guid employeeId, Guid versionId)
	{
		var tenantId = await RequireAccessAsync(employeeId);
		var allowed = await AsyncExecuter.AnyAsync((await ScopedEntriesAsync(tenantId, employeeId))
			.Where(x => x.DocumentVersionId == versionId));
		if (!allowed)
			throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
		var version = await AsyncExecuter.FirstOrDefaultAsync((await AllowedVersionsAsync(tenantId, employeeId))
			.Where(x => x.Id == versionId)) ?? throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
		return new DocumentDto
		{
			Content = await documentReader.ReadBlobAsync(version.BlobName),
			FileName = version.FileName,
			ContentType = "application/octet-stream",
			Size = version.Size
		};
	}

	public async Task<StaffServiceBookClearanceDto> GetClearanceAsync(Guid employeeId)
	{
		await RequireAccessAsync(employeeId);
		var loans = await library.ReadAsync(employeeId);
		return new StaffServiceBookClearanceDto(loans.Status, loans.OutstandingLoanCount,
			await library.ReadCustodyCountAsync(employeeId));
	}

	public async Task<byte[]> GetInspectionAsync(Guid employeeId, int offset)
	{
		var book = await GetBookAsync(employeeId, offset);
		return StaffServiceBookPdf.Render(book, offset / MaxReportEntries + 1);
	}

	public async Task<StaffProbationDuePage> GetProbationDueAsync(int offset)
	{
		const int pageSize = 25;
		var tenantId = RequireTenant();
		var scope = await userScope.GetUserScopeAsync(CurrentUser.Id!.Value);
		scopedEmployees.EnsureHasConcreteHrAccess(scope, nameof(GetProbationDueAsync));
		var employeesInScope = (await scopedEmployees.BuildScopedEmployeeQueryAsync(scope))
			.Where(x => x.TenantId == tenantId && x.EmployeeStatusType != EmployeeStatusType.Left &&
				x.EmployeeStatusType != EmployeeStatusType.Retired);
		var current = CurrentDecisions((await entries.GetQueryableAsync()).Where(x => x.TenantId == tenantId));
		var rows = from staff in employeesInScope
			let dueDate = current.Where(x => x.EmployeeId == staff.Id &&
				(x.Type == StaffServiceEventType.Appointment || x.Type == StaffServiceEventType.ProbationExtension))
				.OrderByDescending(x => x.EffectiveDate).ThenByDescending(x => x.RecordedAt).ThenByDescending(x => x.Id)
				.Select(x => x.ProbationEndDate).FirstOrDefault()
			where dueDate.HasValue && !current.Any(x => x.EmployeeId == staff.Id &&
				(x.Type == StaffServiceEventType.Exit || x.Type == StaffServiceEventType.Confirmation))
			orderby dueDate, staff.EmployeeCode, staff.Id
			select new { staff.Id, staff.FirstName, staff.LastName, staff.EmployeeCode, Date = dueDate.Value };
		var page = await AsyncExecuter.ToListAsync(rows.Skip(offset).Take(pageSize + 1));
		return new StaffProbationDuePage(Today, page.Take(pageSize).Select(x => new StaffProbationDueRow(x.Id,
			string.Join(' ', new[] { x.FirstName, x.LastName }.Where(name => !string.IsNullOrWhiteSpace(name))),
			x.EmployeeCode, x.Date)).ToList(), page.Count > pageSize);
	}

	private async Task<Guid?> ResolveEvidenceAsync(Guid tenantId, Guid employeeId, RecordStaffServiceEventRequest input)
	{
		if (input.DocumentVersionId is Guid versionId)
		{
			var version = await AsyncExecuter.FirstOrDefaultAsync((await AllowedVersionsAsync(tenantId, employeeId))
				.Where(x => x.Id == versionId));
			if (version == null)
				throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
			return version.Id;
		}
		if (input.DocumentId is not Guid documentId)
			return null;
		var employee = await employees.GetAsync(employeeId);
		var document = employee.Documents.FirstOrDefault(x => x.Id == documentId && x.TenantId == tenantId)
			?? throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
		if (!evidencePolicy.IsAllowed(tenantId, document.DocumentNameId))
			throw new BusinessException(HRErrorCodes.EmployeeDocumentNotFound);
		var pinned = await documents.PinCurrentVersionAsync(document);
		await employees.UpdateAsync(employee);
		return pinned;
	}

	private async Task<Guid> RequireAccessAsync(Guid employeeId)
	{
		var tenantId = RequireTenant();
		await authorization.CheckEmployeeScopedPermissionAsync(employeeId,
			ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View);
		return tenantId;
	}

	private Guid RequireTenant() => CurrentTenant.Id is Guid tenantId && CurrentUser.Id.HasValue &&
		CurrentUser.TenantId == tenantId ? tenantId : throw new AbpAuthorizationException();

	private async Task<IQueryable<StaffServiceBookEntry>> ScopedEntriesAsync(Guid tenantId, Guid employeeId) =>
		(await entries.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.EmployeeId == employeeId);

	private static IQueryable<StaffServiceBookEntry> CurrentDecisions(IQueryable<StaffServiceBookEntry> query) =>
		query.Where(x => !x.Historical &&
			(x.Type == StaffServiceEventType.Appointment || x.Type == StaffServiceEventType.ProbationExtension ||
			 x.Type == StaffServiceEventType.Confirmation || x.Type == StaffServiceEventType.Exit) &&
			!query.Any(other => other.CorrectsEntryId == x.Id));

	private async Task<IQueryable<StaffDocumentVersion>> AllowedVersionsAsync(Guid tenantId, Guid employeeId)
	{
		var allowedSettings = evidencePolicy.GetAllowedSettings(tenantId);
		return (await versions.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.EmployeeId == employeeId &&
			x.DocumentSettingId.HasValue && allowedSettings.Contains(x.DocumentSettingId.Value));
	}

	private void Validate(RecordStaffServiceEventRequest input)
	{
		if (input.RequestId == Guid.Empty || !Enum.IsDefined(input.Type) ||
			string.IsNullOrWhiteSpace(input.Summary) || string.IsNullOrWhiteSpace(input.Authority))
			throw new UserFriendlyException("Enter the milestone, summary and deciding or recording authority.");
		if (!input.Historical && !input.EffectiveDate.HasValue)
			throw new UserFriendlyException("Enter the effective date for this milestone.");
		if (input.HistoricalPeriodStart.HasValue && !input.Historical)
			throw new UserFriendlyException("A prior employment date belongs to a historical entry.");
		if (input.Type == StaffServiceEventType.Exit && !input.Historical && input.EffectiveDate > Today)
			throw new UserFriendlyException("Record notice now and finalize the exit on the agreed last working day.");
		if (input.ProbationEndDate.HasValue && (input.ProbationEndDate < input.EffectiveDate ||
			input.Type is not (StaffServiceEventType.Appointment or StaffServiceEventType.ProbationExtension)))
			throw new UserFriendlyException("Choose a valid probation end date for this milestone.");
		if (!input.Historical && input.Type == StaffServiceEventType.ProbationExtension && !input.ProbationEndDate.HasValue)
			throw new UserFriendlyException("Enter the new probation end date.");
		if (input.DocumentId.HasValue && input.DocumentVersionId.HasValue)
			throw new UserFriendlyException("Select either the current document or one exact version.");
		if (input.CorrectsEntryId.HasValue && string.IsNullOrWhiteSpace(input.CorrectionReason))
			throw new UserFriendlyException("Enter a reason for the correction.");
		if (input.JoiningDate.HasValue && input.Type != StaffServiceEventType.Appointment)
			throw new UserFriendlyException("A joining date belongs to an appointment.");
		if ((!string.IsNullOrWhiteSpace(input.EmploymentBasis) || input.NoticeDays.HasValue) &&
			input.Type is not (StaffServiceEventType.Appointment or StaffServiceEventType.TermsChange))
			throw new UserFriendlyException("Record employment terms against an appointment or terms change.");
		if (!string.IsNullOrWhiteSpace(input.RoleOrPosting) &&
			input.Type is not (StaffServiceEventType.Appointment or StaffServiceEventType.PostingChange))
			throw new UserFriendlyException("Record the role or posting against an appointment or posting change.");
	}

	internal static DateOnly? GetProbationDueDate(IReadOnlyCollection<StaffServiceBookEntry> active)
	{
		if (active.Any(x => x.Type is StaffServiceEventType.Confirmation or StaffServiceEventType.Exit))
			return null;
		return active.OrderByDescending(x => x.EffectiveDate).ThenByDescending(x => x.RecordedAt)
			.ThenByDescending(x => x.Id).Select(x => x.ProbationEndDate).FirstOrDefault();
	}

	private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	private static StaffServiceEventDto ToDto(StaffServiceBookEntry entry, bool superseded, string? evidenceFileName = null) => new(entry.Id, entry.Type,
		entry.EffectiveDate, entry.DecisionDate, entry.ProbationEndDate, entry.HistoricalPeriodStart, entry.Historical,
		entry.Authority, entry.Summary, entry.PaperReference,
		evidenceFileName == null ? null : entry.DocumentVersionId, entry.CorrectsEntryId,
		entry.CorrectionReason, entry.RecordedBy, entry.RecordedAt, superseded, evidenceFileName,
		entry.DocumentVersionId.HasValue && evidenceFileName == null, entry.JoiningDate, entry.EmploymentBasis,
		entry.RoleOrPosting, entry.NoticeDays);
}
