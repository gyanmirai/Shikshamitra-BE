using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Notifications;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Submit direct and section-based reviews without activating issuance.</summary>
public class PayrollSubmissionCreator(
	PayrollApprovalAccess access,
	PayrollSubmissionReader reader,
	PayrollSubmissionTransaction transaction,
	PayrollSubmissionBatchStore batches,
	PayrollSubmissionEvidence evidence,
	PayrollPreviewReviewGuard previews,
	PayrollAcademicYearScopeResolver academicYears,
	PayrollSubmissionRouting routing,
	PayrollSubmissionJournal journal,
	HrNotificationCapture notifications) : ITransientDependency
{
	internal async Task<PayrollSubmissionDto> SubmitAsync(SubmitPayrollCommand command)
	{
		var (year, month, period) = PayrollRunRules.ParseMonth(command.Month);
		var ids = command.EmployeeIds.Order().ToList();
		if (command.CommandKey == Guid.Empty || ids.Count == 0 || ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Count)
			throw new BusinessException("PAYROLL_SUBMISSION_SELECTION_INVALID");
		return await transaction.UnderFenceAsync(period, async revision =>
		{
			var actor = access.ActorId;
			if (!await access.CanAsync(actor, Permission.View, Permission.Submit) || !await access.CoversAsync(actor, ids))
				throw new AbpAuthorizationException();
			var academicYear = await academicYears.ResolveAsync(command.AcademicYearId, year, month);
			var fingerprint = PayrollSubmissionEvidence.Fingerprint(new
			{
				period, academicYear, ids, command.PreviewRunId, command.SelfFinalize,
				command.PreviousSubmissionId, command.ExpectedSettingsVersion
			});
			var recorded = await journal.ReplayAsync("submit", command.CommandKey, fingerprint);
			if (recorded != null) return recorded;
			var setting = await access.ReadSettingsAsync();
			if (setting?.Mode != PayrollApprovalSettings.Active) throw new BusinessException("PAYROLL_WORKFLOW_NOT_ACTIVE");
			if (setting.Version != command.ExpectedSettingsVersion) throw new BusinessException("PAYROLL_SETTINGS_VERSION_CONFLICT");
			var approver = command.SelfFinalize ? actor : await routing.SelectApproverAsync(setting, ids);
			if (command.SelfFinalize && (!setting.AllowSelfFinalization || !await access.CanApproveAsync(actor, true)))
				throw new BusinessException("PAYROLL_APPROVER_UNAVAILABLE");
			if (command.PreviousSubmissionId is { } previousId)
			{
				var previous = await reader.GetBatchAsync(previousId);
				var previousRows = (await reader.ReadRowsAsync(previous)).Select(x => x.EmployeeId).ToHashSet();
				if (previous.SubmitterId != actor || previous.Month != period || previous.AcademicYearId != academicYear ||
					previous.State is not (PayrollSubmission.Returned or PayrollSubmission.Withdrawn) ||
					!ids.All(previousRows.Contains) || !await access.CoversAsync(actor, previousRows))
					throw new BusinessException("PAYROLL_RESUBMISSION_INVALID");
			}
			await previews.EnsureCurrentAsync(command.PreviewRunId, period, academicYear, ids);
			var ready = await evidence.ReadCurrentAsync(access.TenantId, command.PreviewRunId, revision, period, academicYear, ids)
				?? throw new BusinessException("PAYROLL_SUBMISSION_REVIEW_REQUIRED");
			var staffClaims = await batches.ReadAvailableClaimsAsync(period, ids);
			var batch = await batches.CreateBatchAsync(command, period, academicYear, revision, setting.Version,
				ready, staffClaims, approver);
			var roles = new PayrollSubmissionRoles(true, command.SelfFinalize, false);
			var result = await journal.RecordAsync(batch, setting, roles, "submit", command.CommandKey, fingerprint, null, false);
			await notifications.PayrollChangedAsync(batch);
			return result;
		});
	}

	internal async Task<List<PayrollSubmissionDto>> SubmitSectionsAsync(SubmitPayrollCommand command)
	{
		var (year, month, period) = PayrollRunRules.ParseMonth(command.Month);
		var ids = command.EmployeeIds.Order().ToList();
		if (command.CommandKey == Guid.Empty || ids.Count == 0 || ids.Contains(Guid.Empty) ||
			ids.Distinct().Count() != ids.Count || command.SelfFinalize || command.PreviousSubmissionId.HasValue)
			throw new BusinessException("PAYROLL_SUBMISSION_SELECTION_INVALID");
		return await transaction.UnderFenceAsync(period, async revision =>
		{
			var actor = access.ActorId;
			if (!await access.CanAsync(actor, Permission.View, Permission.Submit) || !await access.CoversAsync(actor, ids))
				throw new AbpAuthorizationException();
			var academicYear = await academicYears.ResolveAsync(command.AcademicYearId, year, month);
			var fingerprint = PayrollSubmissionEvidence.Fingerprint(new
			{
				period, academicYear, ids, command.PreviewRunId, command.ExpectedSettingsVersion,
				Assignments = command.SectionAssignments?.OrderBy(x => x.Key)
			});
			var recorded = await journal.ReplaySectionsAsync(command.CommandKey, fingerprint);
			if (recorded != null) return recorded;
			var setting = await access.ReadSettingsAsync();
			if (setting?.Mode is not (PayrollApprovalSettings.SectionReview or PayrollApprovalSettings.Combined))
				throw new BusinessException("PAYROLL_WORKFLOW_NOT_ACTIVE");
			if (setting.Version != command.ExpectedSettingsVersion) throw new BusinessException("PAYROLL_SETTINGS_VERSION_CONFLICT");
			var results = await routing.CreateReviewsAsync(command, period, academicYear, revision, ids, setting);
			await journal.RecordSectionsAsync(command.CommandKey, fingerprint, results);
			return results;
		});
	}
}
