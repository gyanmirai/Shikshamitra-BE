using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using PayrollPermission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;
using PayslipPermission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Applies the school's payroll approval setting to reissued and settled corrections.</summary>
public class PayslipCorrectionApproval(PayrollApprovalAccess payroll, HrAuditWriter audit) : ITransientDependency
{
	private static readonly string[] ApprovePermissions = [PayslipPermission.View, PayrollPermission.View, PayrollPermission.Lock];
	private static readonly string[] PreparePermissions = [.. ApprovePermissions, PayslipPermission.Add, PayrollPermission.Adjustments];
	private static readonly string[] SelfFinalizePermissions = [.. PreparePermissions, PayrollPermission.Add, PayrollPermission.Submit];

	internal async Task<bool> IsRequiredAsync() => IsRequired(await payroll.PeekSettingsAsync());

	internal async Task<PayslipCorrectionApprovalDto?> DescribeAsync(PayslipCorrection correction)
	{
		if (!correction.IsActive) return null;
		var setting = await payroll.ReadSettingsAsync();
		var required = IsRequired(setting);
		var approver = required && setting!.ApproverId is { } id ? await payroll.GetSectionReviewerNameAsync(id) : null;
		if (correction.Status != "REVIEWED") return new(required, approver, false, null);
		var decision = await DecideAsync(correction, setting);
		return new(required, approver, decision.Allowed, decision.BlockedCode);
	}

	// Call under the payroll fence, which also serializes approval setting changes.
	internal async Task EnsureCanCompleteAsync(PayslipCorrection correction)
	{
		var decision = await DecideAsync(correction, await payroll.ReadSettingsAsync());
		if (decision.Allowed) return;
		if (decision.BlockedCode is { } code) throw new BusinessException(code);
		throw new AbpAuthorizationException();
	}

	internal async Task RecordAsync(PayslipCorrection correction)
	{
		var setting = await payroll.ReadSettingsAsync();
		var reissued = correction.ResultDocumentId.HasValue;
		await audit.WriteAsync(correction.AcademicYearId, "payslip_correction", correction.Id, correction.SourceMonth,
			reissued ? "reissue" : "settle",
			reissued ? "Reissued a payslip from a reviewed correction." : "Settled a paid payslip correction in a later payroll.",
			correction.Reason, context: new
			{
				correction.EmployeeId, correction.SourceDocumentId, correction.ResultDocumentId, correction.SettlementMonth,
				StartedBy = correction.CreatorId, correction.CalculatedBy, correction.ReviewedBy,
				ApprovalMode = setting?.Mode ?? PayrollApprovalSettings.Legacy, ApprovalVersion = setting?.Version ?? 0,
				setting?.ApproverId, AllowSelfFinalization = setting?.AllowSelfFinalization ?? false
			});
	}

	private static bool IsRequired(PayrollApprovalSettings? setting) =>
		setting?.Mode is PayrollApprovalSettings.Active or PayrollApprovalSettings.Paused;

	private async Task<Decision> DecideAsync(PayslipCorrection correction, PayrollApprovalSettings? setting)
	{
		var actor = payroll.ActorId;
		if (setting?.Mode == PayrollApprovalSettings.Paused) return new(false, HRErrorCodes.PayslipCorrectionApprovalPaused);
		if (setting?.Mode != PayrollApprovalSettings.Active) return new(await payroll.CanAsync(actor, PreparePermissions), null);
		// Without a recorded calculation author, independence cannot be proven. Recalculating records one.
		if (!correction.CalculatedBy.HasValue) return new(false, HRErrorCodes.PayslipConflict);

		var prepared = correction.WasPreparedBy(actor);
		if (setting.ApproverId == actor && !prepared && await payroll.CanAsync(actor, ApprovePermissions) &&
			await payroll.CoversAsync(actor, [correction.EmployeeId]))
			return new(true, null);
		if (setting.AllowSelfFinalization && await payroll.CanAsync(actor, SelfFinalizePermissions)) return new(true, null);
		if (setting.ApproverId != actor || !prepared) return new(false, HRErrorCodes.PayslipCorrectionApproverRequired);
		// Recalculating replaces the calculation and review authors, but never the person who started the correction.
		return new(false, correction.CreatorId == actor
			? HRErrorCodes.PayslipCorrectionStartedByApprover : HRErrorCodes.PayslipCorrectionIndependentApproverRequired);
	}

	private sealed record Decision(bool Allowed, string? BlockedCode);
}
