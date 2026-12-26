using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

internal static partial class PayrollRunItemBuilder
{
	public static RunPayrollItem BuildPayrollItem(
		Employee employee,
		List<EmployeeAttendance> attendanceRecords,
		EmployeePayrollDetails? payrollDetails,
		List<EmployeePayrollComponent> components,
		List<PayrollAdjustment> adjustments,
		PayrollBasisDaysResult basis,
		int year,
		int month,
		IReadOnlyList<Holiday> holidays,
		IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>? leaveUnitsByDate,
		HrResolvedPolicies resolvedPolicies,
		string holidayImpactJson,
		bool isLocked,
		PayrollRunReview? review,
		decimal? previousMonthNetPay,
		IReadOnlyList<string>? additionalIssueCodes = null,
		DateOnly? employmentStartDate = null,
		EmployeeWorkSchedule? shift = null,
		PayrollStatutoryRuleSet? statutoryRules = null,
		EmployeeCompensationRevision? compensationRevision = null,
		FrozenAttendancePolicy? frozenAttendancePolicy = null)
	{
		var resolvedShift = shift;
		var itemAttendancePolicyWarnings = new List<string>();
		var issueCodes = (additionalIssueCodes ?? Array.Empty<string>()).ToList();
		var lateArrivalDeductionWarning = frozenAttendancePolicy is not null ? null :
			PayrollLateArrivalDeductionDiagnostics.BuildConfigurationWarning(
				employee,
				attendanceRecords,
				year,
				month,
				resolvedPolicies.AttendancePolicy,
				resolvedShift);
		if (!string.IsNullOrWhiteSpace(lateArrivalDeductionWarning))
		{
			issueCodes.Add(IssueCodes.AttendanceSalaryDeductionConfiguration);
			itemAttendancePolicyWarnings.Add(lateArrivalDeductionWarning);
		}

		if (statutoryRules?.ProvidentFund != null)
		{
			var period = statutoryRules.PfPeriod ?? new PfWagePeriod(new DateTime(year, month, 1));
			statutoryRules = statutoryRules with { PfPeriod = period };
		}
		var compensation = BuildCompensationProjection(compensationRevision, components, statutoryRules);
		var target = !isLocked && compensationRevision is { SalaryBasis: SalaryInputBasis.EmployerCost, ProtectionPolicy: CompensationProtectionPolicy.ProtectEmployerCost } &&
			compensation?.ExpectedApplicationChange != true ? compensationRevision.ProtectedMonthlyAmount : (decimal?) null;
		if (frozenAttendancePolicy is null && EmployeeLifecycleEligibility.FindLastPaidDay(employee, year, month) is { } lastDay)
			basis = basis with { EmploymentEndDate = lastDay };
		if (EmployeeLifecycleEligibility.IsFinalPayMonthAfterExit(employee, year, month))
			statutoryRules = statutoryRules == null ? null : statutoryRules with { IsAfterEmployment = true, EmployeeStateInsurance = null };
		var preview = PayrollRunItemPreview.Prepare(
			attendanceRecords,
			components,
			adjustments,
			basis,
			year,
			month,
			holidays,
			leaveUnitsByDate,
			previousMonthNetPay,
			employmentStartDate,
			resolvedShift,
			resolvedPolicies.AttendancePolicy,
			statutoryRules, target, frozenAttendancePolicy);
		// A monthly amount cannot identify which side of 17 September an unpaid day falls on.
		if (statutoryRules?.PfPeriod is { IsTransition: true } && statutoryRules.StatutoryProfile?.ApplyPf != false &&
			preview.AttendanceSummary.PayableDays != basis.BasisDays)
			issueCodes.Add(IssueCodes.PfRuleReviewRequired);
		if (preview.AttendanceSummary.MissingDates.Count > 0)
		{
			issueCodes.Add(IssueCodes.PayrollDayCoverageRequired);
			itemAttendancePolicyWarnings.Add("Missing attendance: " + string.Join(", ",
				preview.AttendanceSummary.MissingDates.Order().Select(date => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))));
		}
		if (preview.Computation.Deductions.Count(line => Statutory.SalaryTdsCalculator.IsIncomeTax(line.Source.Name)) > 1)
			issueCodes.Add(IssueCodes.DuplicateTds);
		var protection = preview.Computation.Protection;
		if (protection is { Status: not "BLOCKED" })
			compensation = new CompensationProjection(protection.MonthlyTarget, 0m, false, false);
		if (compensation?.HasVariance == true || protection?.Status == "BLOCKED")
		{
			issueCodes.Add(compensation?.ExpectedApplicationChange == true ? "STATUTORY_APPLICATION_COST_VARIANCE" : IssueCodes.CompensationTargetVariance);
		}

		var monthStart = new DateOnly(year, month, 1);
		var firstDay = employmentStartDate > monthStart ? employmentStartDate.Value : monthStart;
		var lastPaidDay = basis.EmploymentEndDate ?? monthStart.AddMonths(1).AddDays(-1);
		// Nobody has attendance in a month that began after their last working day. Calendar and manual
		// days also pay staff whose days that month were all holidays, so there is nothing to mark.
		var needsNoAttendance = basis.EmploymentEndDate < monthStart ||
			(basis.EffectiveMode != DayCalculationType.WorkingDays && basis.WorkingUnitsByDate is { } scheduled &&
			 !scheduled.Any(day => day.Value > 0m && day.Key >= firstDay && day.Key <= lastPaidDay));
		return new RunPayrollItem
		{
			EmployeeId = employee.Id,
			IsLocked = isLocked,
			ReviewStatus = isLocked ? ReviewStatuses.Locked : review == null ? ReviewStatuses.Pending : ReviewStatuses.Reviewed,
			ReviewedByUserId = review?.ReviewedByUserId,
			ReviewedAt = review?.ReviewedAt,
			EmployeeName = PayrollRunRules.FormatEmployeeName(employee),
			EmployeeIdentifier = employee.EmployeeCode ?? string.Empty,
			IsTeaching = employee.EmployeeGroup == EmployeeGroupType.Teaching,
			BasicSalary = preview.Computation.BasicSalary,
			GrossSalary = preview.Computation.GrossSalary,
			FullGrossSalary = preview.Computation.FullGrossSalary,
			TotalDeduction = preview.Computation.TotalDeduction,
			EmployerContributionTotal = preview.Computation.EmployerContributionTotal,
			EmployerCost = (preview.Computation.TotalEarnings + preview.Computation.EmployerContributionTotal),
			SalaryProtection = preview.Computation.Protection,
			CompensationRevisionId = compensationRevision?.Id,
			CompensationRevisionNumber = compensationRevision?.RevisionNumber,
			CompensationSalaryBasis = compensationRevision == null ? null : ToContractEnum(compensationRevision.SalaryBasis.ToString()),
			CompensationProtectionPolicy = compensationRevision == null ? null : ToContractEnum(compensationRevision.ProtectionPolicy.ToString()),
			CompensationQuotedAmount = compensationRevision == null ? null : compensationRevision.QuotedMonthlyAmount,
			CompensationProtectedAmount = compensationRevision == null ? null : compensationRevision.ProtectedMonthlyAmount,
			CompensationNormalizedProtectedAmount = compensation == null ? null : compensation.NormalizedProtectedAmount,
			CompensationTargetDifference = compensation == null ? null : compensation.Difference,
			NetPay = preview.Computation.NetPay,
			PreviousMonthNetPay = previousMonthNetPay,
			NetPayDelta = preview.NetPayDelta,
			NetPayDeltaPercent = preview.NetPayDeltaPercent,
			IssueCodes = issueCodes
				.Concat(preview.Computation.StatutoryIssueCodes)
				.Concat(PayrollIssueCodeBuilder.Build(payrollDetails, components, basis.BasisDays, preview.Computation.PayableDays, preview.Computation.NetPay, previousMonthNetPay, preview.NetPayDeltaPercent, needsNoAttendance || preview.HasAttendanceEvidence))
				.Distinct()
				.ToList(),
			PresentDays = preview.AttendanceSummary.PresentDays,
			HalfWorkingDays = preview.AttendanceSummary.HalfWorkingDays,
			TotalWorkingDays = basis.BasisDays,
			PayableDays = preview.Computation.PayableDays,
			ProrationFactor = preview.Computation.ProrationFactor,
			LastEmploymentDay = basis.EmploymentEndDate ?? PayrollRunRules.GetPayrollMonthEndDate(year, month),
			DayCalculationMode = PayrollDayCalculationApiLabels.ToApiString(basis.EffectiveMode),
			UsedDefaultDayCalculation = basis.UsedTenantDefault,
			PayrollPolicyId = resolvedPolicies.PayrollPolicy.Id,
			PayrollPolicyVersion = resolvedPolicies.PayrollPolicy.Version,
			AttendancePolicyId = frozenAttendancePolicy?.Id ?? resolvedPolicies.AttendancePolicy.Id,
			AttendancePolicyVersion = frozenAttendancePolicy?.Version ?? resolvedPolicies.AttendancePolicy.Version,
			WorkCalendarPolicyId = resolvedPolicies.PayrollWorkCalendarPolicy.Id,
			WorkCalendarPolicyVersion = resolvedPolicies.PayrollWorkCalendarPolicy.Version,
			HolidayImpactJson = holidayImpactJson,
			BasisDays = basis.BasisDays,
			PayableUnits = preview.Computation.PayableDays,
			PayrollAttendanceSource = "raw_attendance",
			AttendancePolicyWarnings = itemAttendancePolicyWarnings,
			EarningComponents = preview.Computation.Earnings.Select(PayrollRunProjection.ToComponentItem).ToList(),
			DeductionComponents = preview.Computation.Deductions.Select(PayrollRunProjection.ToComponentItem).ToList(),
			EmployerContributions = preview.Computation.EmployerContributions.Select(PayrollRunProjection.ToEmployerContributionItem).ToList(),
			ProvidentFundRuleId = preview.Computation.ProvidentFundRuleId,
			ProvidentFundRuleVersion = preview.Computation.ProvidentFundRuleVersion,
			ProfessionalTaxRuleId = preview.Computation.ProfessionalTaxRuleId,
			ProfessionalTaxRuleVersion = preview.Computation.ProfessionalTaxRuleVersion,
			EsiCalculationDetailsJson = System.Text.Json.JsonSerializer.Serialize(preview.Computation.EsiCalculation),
			StatutoryApplicationJson = System.Text.Json.JsonSerializer.Serialize(preview.Computation.StatutoryApplication),
			LeaveUnitsByTypeJson = JsonSerializer.Serialize((leaveUnitsByDate ?? new Dictionary<DateOnly, PayrollLeaveUnits>())
				.Where(x => (!employmentStartDate.HasValue || x.Key >= employmentStartDate.Value) &&
					(!basis.EmploymentEndDate.HasValue || x.Key <= basis.EmploymentEndDate.Value))
				.SelectMany(x => x.Value.ByType).GroupBy(x => x.Key).ToDictionary(x => x.Key, x => x.Sum(y => y.Value))),
			EsiConfigurationId = preview.Computation.EsiConfigurationId,
			EmployeeStateInsuranceRuleId = preview.Computation.EmployeeStateInsuranceRuleId,
			EmployeeStateInsuranceRuleVersion = preview.Computation.EmployeeStateInsuranceRuleVersion,
			EmployeeStateInsuranceWages = preview.Computation.EmployeeStateInsuranceWages,
			EmployeeStateInsuranceGovernmentContribution = preview.Computation.EmployeeStateInsuranceGovernmentContribution,
			EmployeeStateInsuranceCoverageDecision = preview.Computation.EmployeeStateInsuranceCoverageDecision,
			EmployeeStateInsuranceNumber = preview.Computation.EmployeeStateInsuranceNumber,
			EmployeeStateInsuranceContributionPeriodStart = preview.Computation.EmployeeStateInsuranceContributionPeriodStart,
			EmployeeStateInsuranceContributionPeriodEnd = preview.Computation.EmployeeStateInsuranceContributionPeriodEnd,
			PayrollAdjustments = adjustments.Select(PayrollRunProjection.ToAdjustmentDto).ToList()
		};
	}
}
