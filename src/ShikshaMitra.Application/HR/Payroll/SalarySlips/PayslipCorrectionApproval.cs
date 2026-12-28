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
		var selected = await SelectApproverAsync(correction, setting);
		var approver = selected is Guid id ? await payroll.GetSectionReviewerNameAsync(id) : null;
		if (correction.Status != "REVIEWED") return new(required, approver, false, null);
		var decision = await DecideAsync(correction, setting, selected);
		return new(required, approver, decision.Allowed, decision.BlockedCode);
	}

	// Call under the payroll fence, which also serializes approval setting changes.
	internal async Task EnsureCanCompleteAsync(PayslipCorrection correction)
	{
		var setting = await payroll.ReadSettingsAsync();
		var decision = await DecideAsync(correction, setting, await SelectApproverAsync(correction, setting));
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
				setting?.ApproverId, setting?.AlternateApproverId, AllowSelfFinalization = setting?.AllowSelfFinalization ?? false
			});
	}

	private static bool IsRequired(PayrollApprovalSettings? setting) =>
		setting?.Mode is PayrollApprovalSettings.Active or PayrollApprovalSettings.Paused
			or PayrollApprovalSettings.Combined or PayrollApprovalSettings.CombinedPaused;

	private Task<Guid?> SelectApproverAsync(PayslipCorrection correction, PayrollApprovalSettings? setting) =>
		SelectApproverAsync(payroll, setting, correction.EmployeeId, correction.CreatorId, correction.CalculatedBy, correction.ReviewedBy);

	internal static async Task<Guid?> SelectApproverAsync(PayrollApprovalAccess access, PayrollApprovalSettings? setting,
		Guid employeeId, Guid? creator, Guid? calculator, Guid? reviewer)
	{
		if (!IsRequired(setting) || setting?.ApproverId is not Guid primary) return null;
		if (setting.AlternateApproverId is Guid alternate && alternate != creator && alternate != calculator && alternate != reviewer &&
			(primary == creator || primary == calculator || primary == reviewer ||
				!await access.CanBeDesignatedApproverAsync(primary) || !await access.CoversAsync(primary, [employeeId])))
			return alternate;
		return primary;
	}

	private async Task<Decision> DecideAsync(PayslipCorrection correction, PayrollApprovalSettings? setting, Guid? selected)
	{
		var actor = payroll.ActorId;
		if (setting?.IsPaused == true) return new(false, HRErrorCodes.PayslipCorrectionApprovalPaused);
		if (setting == null || !IsRequired(setting)) return new(await payroll.CanAsync(actor, PreparePermissions), null);
		// Without a recorded calculation author, independence cannot be proven. Recalculating records one.
		if (!correction.CalculatedBy.HasValue) return new(false, HRErrorCodes.PayslipConflict);

		var prepared = correction.WasPreparedBy(actor);
		if (selected == actor && !prepared && await payroll.CanAsync(actor, ApprovePermissions) &&
			await payroll.CoversAsync(actor, [correction.EmployeeId]))
			return new(true, null);
		if (setting.Mode == PayrollApprovalSettings.Active && setting.AllowSelfFinalization && await payroll.CanAsync(actor, SelfFinalizePermissions)) return new(true, null);
		if (selected != actor || !prepared) return new(false, HRErrorCodes.PayslipCorrectionApproverRequired);
		// Recalculating replaces the calculation and review authors, but never the person who started the correction.
		return new(false, correction.CreatorId == actor
			? HRErrorCodes.PayslipCorrectionStartedByApprover : HRErrorCodes.PayslipCorrectionIndependentApproverRequired);
	}

	private sealed record Decision(bool Allowed, string? BlockedCode);
}
