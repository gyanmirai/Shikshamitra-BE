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
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Employees;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View)]
public partial class StaffServiceBookAppService(
	IEmployeeAuthorizationService authorization,
	IEmployeeRepository employees,
	IRepository<StaffServiceBookEntry, Guid> entries,
	IRepository<StaffDocumentVersion, Guid> versions,
	EmployeeDocumentManager documents,
	EmployeeDocumentReadService documentReader,
	IStaffServiceBookWriteLock writeLock,
	LibraryStaffClearanceReader library,
	IConfiguration configuration,
	HrUserScopeAccessService userScope,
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
			page.Count > MaxReportEntries, employee.PreviousEmploymentId.HasValue, employee.AwaitingRehireApproval);
	}

	public async Task<StaffServiceBookClearanceDto> GetClearanceAsync(Guid employeeId)
	{
		var tenantId = await RequireAccessAsync(employeeId);
		var query = await ScopedEntriesAsync(tenantId, employeeId);
		var reviews = await AsyncExecuter.ToListAsync(query.Where(x => !x.Historical &&
			(x.Type == StaffServiceEventType.EquipmentReviewed || x.Type == StaffServiceEventType.SettlementReviewed))
			.Select(x => x.Type).Distinct());
		var loans = await library.ReadAsync(employeeId);
		return new StaffServiceBookClearanceDto(loans.Status, loans.OutstandingLoanCount,
			await library.ReadCustodyCountAsync(employeeId), reviews.Contains(StaffServiceEventType.EquipmentReviewed),
			reviews.Contains(StaffServiceEventType.SettlementReviewed));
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

	internal static DateOnly? GetProbationDueDate(IReadOnlyCollection<StaffServiceBookEntry> active)
	{
		if (active.Any(x => x.Type is StaffServiceEventType.Confirmation or StaffServiceEventType.Exit))
			return null;
		return active.OrderByDescending(x => x.EffectiveDate).ThenByDescending(x => x.RecordedAt)
			.ThenByDescending(x => x.Id).Select(x => x.ProbationEndDate).FirstOrDefault();
	}

	private static StaffServiceEventDto ToDto(StaffServiceBookEntry entry, bool superseded, string? evidenceFileName = null) => new(entry.Id, entry.Type,
		entry.EffectiveDate, entry.DecisionDate, entry.ProbationEndDate, entry.HistoricalPeriodStart, entry.Historical,
		entry.Authority, entry.Summary, entry.PaperReference,
		evidenceFileName == null ? null : entry.DocumentVersionId, entry.CorrectsEntryId,
		entry.CorrectionReason, entry.RecordedBy, entry.RecordedAt, superseded, evidenceFileName,
		entry.DocumentVersionId.HasValue && evidenceFileName == null, entry.JoiningDate, entry.EmploymentBasis,
		entry.RoleOrPosting, entry.NoticeDays);
}
