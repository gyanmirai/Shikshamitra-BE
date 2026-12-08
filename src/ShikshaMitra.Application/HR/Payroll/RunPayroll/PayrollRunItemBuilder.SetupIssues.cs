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
	public static RunPayrollItem BuildPayrollSetupIssueItem(
		Employee employee,
		List<EmployeeAttendance> attendanceRecords,
		EmployeePayrollDetails? payrollDetails,
		List<EmployeePayrollComponent> components,
		List<PayrollAdjustment> adjustments,
		int year,
		int month,
		bool isLocked,
		PayrollRunReview? review,
		decimal? previousMonthNetPay,
		IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>? leaveUnitsByDate,
		IReadOnlyList<string> issueCodes,
		DateOnly? employmentStartDate = null,
		PayrollStatutoryRuleSet? statutoryRules = null,
		EmployeeCompensationRevision? compensationRevision = null)
	{
		var basis = new PayrollBasisDaysResult(
			DateTime.DaysInMonth(year, month),
			DayCalculationType.TotalMonthDays,
			UsedTenantDefault: true,
			SaturdayWorkPolicy.FullDay);
		var preview = PayrollRunItemPreview.Prepare(
			attendanceRecords,
			components,
			adjustments,
			basis,
			year,
			month,
			Array.Empty<Holiday>(),
			leaveUnitsByDate,
			previousMonthNetPay,
			employmentStartDate,
			statutoryRules: statutoryRules);
		var compensation = BuildCompensationProjection(compensationRevision, components, statutoryRules);
		var resolvedIssueCodes = issueCodes.ToList();
		if (compensation?.HasVariance == true)
		{
			resolvedIssueCodes.Add(IssueCodes.CompensationTargetVariance);
		}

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
			BasicSalary = (double) preview.Computation.BasicSalary,
			GrossSalary = (double) preview.Computation.GrossSalary,
			FullGrossSalary = (double) preview.Computation.FullGrossSalary,
			TotalDeduction = (double) preview.Computation.TotalDeduction,
			EmployerContributionTotal = (double) preview.Computation.EmployerContributionTotal,
			EmployerCost = (double) (preview.Computation.TotalEarnings + preview.Computation.EmployerContributionTotal),
			SalaryProtection = preview.Computation.Protection,
			CompensationRevisionId = compensationRevision?.Id,
			CompensationRevisionNumber = compensationRevision?.RevisionNumber,
			CompensationSalaryBasis = compensationRevision == null ? null : ToContractEnum(compensationRevision.SalaryBasis.ToString()),
			CompensationProtectionPolicy = compensationRevision == null ? null : ToContractEnum(compensationRevision.ProtectionPolicy.ToString()),
			CompensationQuotedAmount = compensationRevision == null ? null : (double) compensationRevision.QuotedMonthlyAmount,
			CompensationProtectedAmount = compensationRevision == null ? null : (double) compensationRevision.ProtectedMonthlyAmount,
			CompensationNormalizedProtectedAmount = compensation == null ? null : (double) compensation.NormalizedProtectedAmount,
			CompensationTargetDifference = compensation == null ? null : (double) compensation.Difference,
			NetPay = (double) preview.Computation.NetPay,
			PreviousMonthNetPay = previousMonthNetPay.HasValue ? (double) previousMonthNetPay.Value : null,
			NetPayDelta = preview.NetPayDelta.HasValue ? (double) preview.NetPayDelta.Value : null,
			NetPayDeltaPercent = preview.NetPayDeltaPercent.HasValue ? (double) preview.NetPayDeltaPercent.Value : null,
			IssueCodes = resolvedIssueCodes
				.Concat(preview.Computation.StatutoryIssueCodes)
				.Concat(PayrollIssueCodeBuilder.Build(payrollDetails, components, basis.BasisDays, preview.Computation.PayableDays, preview.Computation.NetPay, previousMonthNetPay, preview.NetPayDeltaPercent, preview.HasAttendanceEvidence))
				.Distinct()
				.ToList(),
			PresentDays = preview.AttendanceSummary.PresentDays,
			HalfWorkingDays = preview.AttendanceSummary.HalfWorkingDays,
			TotalWorkingDays = (double) basis.BasisDays,
			PayableDays = (double) preview.Computation.PayableDays,
			ProrationFactor = (double) preview.Computation.ProrationFactor,
			DayCalculationMode = PayrollDayCalculationApiLabels.ToApiString(basis.EffectiveMode),
			UsedDefaultDayCalculation = true,
			HolidayImpactJson = "[]",
			BasisDays = (double) basis.BasisDays,
			PayableUnits = (double) preview.Computation.PayableDays,
			PayrollAttendanceSource = "raw_attendance",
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
				.Where(x => !employmentStartDate.HasValue || x.Key >= employmentStartDate.Value)
				.SelectMany(x => x.Value.ByType).GroupBy(x => x.Key).ToDictionary(x => x.Key, x => x.Sum(y => y.Value))),
			EsiConfigurationId = preview.Computation.EsiConfigurationId,
			EmployeeStateInsuranceRuleId = preview.Computation.EmployeeStateInsuranceRuleId,
			EmployeeStateInsuranceRuleVersion = preview.Computation.EmployeeStateInsuranceRuleVersion,
			EmployeeStateInsuranceWages = (double) preview.Computation.EmployeeStateInsuranceWages,
			EmployeeStateInsuranceGovernmentContribution = (double) preview.Computation.EmployeeStateInsuranceGovernmentContribution,
			EmployeeStateInsuranceCoverageDecision = preview.Computation.EmployeeStateInsuranceCoverageDecision,
			EmployeeStateInsuranceNumber = preview.Computation.EmployeeStateInsuranceNumber,
			EmployeeStateInsuranceContributionPeriodStart = preview.Computation.EmployeeStateInsuranceContributionPeriodStart,
			EmployeeStateInsuranceContributionPeriodEnd = preview.Computation.EmployeeStateInsuranceContributionPeriodEnd,
			PayrollAdjustments = adjustments.Select(PayrollRunProjection.ToAdjustmentDto).ToList()
		};
	}
}
