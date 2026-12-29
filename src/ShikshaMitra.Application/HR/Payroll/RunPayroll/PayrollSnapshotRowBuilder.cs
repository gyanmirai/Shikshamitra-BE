using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Uses one effective PF rule and compensation revision for both setup and calculated rows.</summary>
public class PayrollSnapshotRowBuilder(PayrollProvidentFundComponentBuilder providentFund) : ITransientDependency
{
	internal IDisposable BeginReadBatch() => providentFund.BeginReadBatch();

	internal async Task<RunPayrollItem> BuildAsync(
		Employee employee, PayrollComputationInputs inputs, int year, int month, PayrollCorrectionInputs? correction,
		PayrollEmployeeComputationContext? context, List<PayrollAdjustment> adjustments,
		IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>? leaveUnits = null, bool coverageReviewRequired = false,
		PfWagePeriod? period = null, bool firstEnrollmentCandidate = false)
	{
		var id = employee.Id;
		var pay = inputs.Compensation;
		var resolution = pay.CompensationByEmployee.GetValueOrDefault(id);
		var revision = resolution?.Revision;
		var pfRule = await providentFund.ResolveRuleAsync(pay.PfHandledExternally ? null : revision?.PfRuleId, id, year, month);
		var components = PayrollProvidentFundComponentBuilder.AddProvidentFundDeduction(
			id, pfRule, resolution?.Components ?? [], year, month);
		var rules = new PayrollStatutoryRuleSet(
			pfRule,
			revision == null ? [] : pay.ProfessionalTaxSlabs.GetValueOrDefault(revision.StatutoryProfile) ?? [],
			EmployeeLifecycleEligibility.IsEmploymentCessationMonth(employee, year, month),
			pay.EsiContexts.GetValueOrDefault(id), pay.EsiConfigurationId)
		{
			StatutoryProfile = pay.ApplicationProfiles.GetValueOrDefault(id),
			WageTreatments = pay.WageTreatments,
			PfHandledExternally = pay.PfHandledExternally,
			PfPeriod = pfRule == null || period is not { } wagePeriod ? null : wagePeriod with
			{
				FirstEnrollment = firstEnrollmentCandidate && PfEligibilityResolver.Declaration(revision).Membership == "NOT_MEMBER"
			}
		};
		var attendance = inputs.AttendanceByEmployee.GetValueOrDefault(id) ?? [];
		var details = inputs.PayrollDetailsByEmployee.GetValueOrDefault(id);
		var review = correction is null ? inputs.ReviewByEmployee.GetValueOrDefault(id) : null;
		var previousNet = inputs.PreviousMonthNetPayByEmployee.GetValueOrDefault(id);
		var start = PayrollRunRules.GetEffectiveEmploymentStartDate(employee);

		if (context is null)
		{
			string[] issues = revision == null
				? [IssueCodes.PayrollPolicyConfiguration, IssueCodes.CompensationRevisionRequired]
				: [IssueCodes.PayrollPolicyConfiguration];
			return PayrollRunItemBuilder.BuildPayrollSetupIssueItem(employee, attendance, details, components, adjustments,
				year, month, isLocked: false, review, previousNet, leaveUnitsByDate: null, issues, start, rules, revision);
		}

		var itemIssues = context.PayrollPolicyIssueCodes.ToList();
		if (!pay.PfHandledExternally && revision?.PfRuleId is not null && rules.StatutoryProfile?.ApplyPf != false &&
			(pfRule == null || pfRule.RequiresCeilingReview(year, month)))
			itemIssues.Add(IssueCodes.PfRuleReviewRequired);
		if (revision == null) itemIssues.Add(IssueCodes.CompensationRevisionRequired);
		if (coverageReviewRequired) itemIssues.Add(IssueCodes.AttendanceCoverageReviewRequired);

		var frozen = correction?.Frozen;
		return PayrollRunItemBuilder.BuildPayrollItem(employee, attendance, details, components, adjustments,
			context.Basis, year, month, context.WorkCalendarHolidays, leaveUnits, context.ResolvedPolicies,
			context.HolidayImpactJson, isLocked: false, review, previousNet, itemIssues,
			frozen is null ? start : frozen.Basis.Days.Where(day => day.EmploymentEligible).Min(day => day.Date),
			inputs.ShiftsById.GetValueOrDefault(id), rules, revision, frozen?.Basis.MonthlyPolicy);
	}
}
