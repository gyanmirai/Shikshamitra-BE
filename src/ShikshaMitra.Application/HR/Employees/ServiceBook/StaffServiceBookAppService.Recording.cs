using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees;

public partial class StaffServiceBookAppService
{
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
			throw new BusinessException(HRErrorCodes.ServiceBookRecordingPaused);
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
				throw new BusinessException(HRErrorCodes.ServiceBookLatestVersionRequired);
		}
		else if (!input.Historical && input.Type is StaffServiceEventType.Appointment or
			StaffServiceEventType.Confirmation or StaffServiceEventType.Exit &&
			await AsyncExecuter.AnyAsync(query.Where(x => !x.Historical && x.Type == input.Type)))
		{
			throw new BusinessException(HRErrorCodes.ServiceBookDecisionRecorded);
		}

		if (!input.Historical && input.Type == StaffServiceEventType.ProbationExtension &&
			await AsyncExecuter.AnyAsync(CurrentDecisions(query)
				.Where(x => x.Type == StaffServiceEventType.Confirmation || x.Type == StaffServiceEventType.Exit)))
			throw new BusinessException(HRErrorCodes.ServiceBookProbationClosed);

		var evidenceVersionId = input.DocumentId.HasValue || input.DocumentVersionId.HasValue
			? await ResolveEvidenceAsync(tenantId, employeeId, input) : original?.DocumentVersionId;
		if (input.Type == StaffServiceEventType.DocumentIssued && evidenceVersionId == null &&
			string.IsNullOrWhiteSpace(input.PaperReference))
			throw new BusinessException(HRErrorCodes.ServiceBookEvidenceRequired);
		var entry = new StaffServiceBookEntry(input.RequestId, tenantId, employeeId, input.Type,
			input.EffectiveDate, input.DecisionDate, input.ProbationEndDate, input.HistoricalPeriodStart,
			input.Historical, input.Authority.Trim(), input.Summary.Trim(), Clean(input.PaperReference),
			evidenceVersionId, input.CorrectsEntryId, Clean(input.CorrectionReason), CurrentUser.Id!.Value, Clock.Now,
			new StaffServiceTerms(input.JoiningDate, Clean(input.EmploymentBasis), Clean(input.RoleOrPosting), input.NoticeDays));
		await entries.InsertAsync(entry);
		return ToDto(entry, false);
	}

	private void Validate(RecordStaffServiceEventRequest input)
	{
		if (input.RequestId == Guid.Empty || !Enum.IsDefined(input.Type) ||
			string.IsNullOrWhiteSpace(input.Summary) || string.IsNullOrWhiteSpace(input.Authority))
			throw new BusinessException(HRErrorCodes.ServiceBookMilestoneDetailsRequired);
		if (!input.Historical && !input.EffectiveDate.HasValue)
			throw new BusinessException(HRErrorCodes.ServiceBookEffectiveDateRequired);
		if (input.HistoricalPeriodStart.HasValue && !input.Historical)
			throw new BusinessException(HRErrorCodes.ServiceBookHistoricalEntryRequired);
		if (input.Type == StaffServiceEventType.Exit && !input.Historical && input.EffectiveDate > Today)
			throw new BusinessException(HRErrorCodes.ServiceBookExitTooEarly);
		if (input.ProbationEndDate.HasValue && (input.ProbationEndDate < input.EffectiveDate ||
			input.Type is not (StaffServiceEventType.Appointment or StaffServiceEventType.ProbationExtension)))
			throw new BusinessException(HRErrorCodes.ServiceBookProbationEndDateInvalid);
		if (!input.Historical && input.Type == StaffServiceEventType.ProbationExtension && !input.ProbationEndDate.HasValue)
			throw new BusinessException(HRErrorCodes.ServiceBookProbationEndDateRequired);
		if (input.DocumentId.HasValue && input.DocumentVersionId.HasValue)
			throw new BusinessException(HRErrorCodes.ServiceBookEvidenceSelectionInvalid);
		if (input.CorrectsEntryId.HasValue && string.IsNullOrWhiteSpace(input.CorrectionReason))
			throw new BusinessException(HRErrorCodes.ServiceBookCorrectionReasonRequired);
		if (input.JoiningDate.HasValue && input.Type != StaffServiceEventType.Appointment)
			throw new BusinessException(HRErrorCodes.ServiceBookAppointmentRequired);
		if ((!string.IsNullOrWhiteSpace(input.EmploymentBasis) || input.NoticeDays.HasValue) &&
			input.Type is not (StaffServiceEventType.Appointment or StaffServiceEventType.TermsChange))
			throw new BusinessException(HRErrorCodes.ServiceBookEmploymentTermsInvalid);
		if (!string.IsNullOrWhiteSpace(input.RoleOrPosting) &&
			input.Type is not (StaffServiceEventType.Appointment or StaffServiceEventType.PostingChange))
			throw new BusinessException(HRErrorCodes.ServiceBookPostingInvalid);
	}

	private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
