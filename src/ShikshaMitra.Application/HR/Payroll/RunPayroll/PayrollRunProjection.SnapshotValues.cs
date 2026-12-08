using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

internal static partial class PayrollRunProjection
{
	public static bool SnapshotValuesChanged(
		PayrollRunItemSnapshot snapshot,
		RunPayrollItem item,
		string issuesJson,
		string attendancePolicyWarningsJson,
		string earningsJson,
		string deductionsJson,
		string employerContributionsJson,
		string adjustmentsJson) =>
		SalaryProtectionSnapshot.Read(snapshot) != item.SalaryProtection ||
		snapshot.BasicSalary != (decimal) item.BasicSalary ||
		snapshot.GrossSalary != (decimal) item.GrossSalary ||
		snapshot.FullGrossSalary != (decimal) item.FullGrossSalary ||
		snapshot.TotalDeduction != (decimal) item.TotalDeduction ||
		snapshot.EmployerContributionTotal != (decimal) item.EmployerContributionTotal ||
		snapshot.EmployerCost != (decimal) item.EmployerCost ||
		snapshot.CompensationRevisionId != item.CompensationRevisionId ||
		snapshot.CompensationRevisionNumber != item.CompensationRevisionNumber ||
		snapshot.CompensationSalaryBasis != item.CompensationSalaryBasis ||
		snapshot.CompensationProtectionPolicy != item.CompensationProtectionPolicy ||
		snapshot.CompensationQuotedAmount != ToNullableDecimal(item.CompensationQuotedAmount) ||
		snapshot.CompensationProtectedAmount != ToNullableDecimal(item.CompensationProtectedAmount) ||
		snapshot.CompensationNormalizedProtectedAmount != ToNullableDecimal(item.CompensationNormalizedProtectedAmount) ||
		snapshot.CompensationTargetDifference != ToNullableDecimal(item.CompensationTargetDifference) ||
		snapshot.NetPay != (decimal) item.NetPay ||
		snapshot.PresentDays != (decimal) item.PresentDays ||
		snapshot.HalfWorkingDays != (decimal) item.HalfWorkingDays ||
		snapshot.TotalWorkingDays != (decimal) item.TotalWorkingDays ||
		snapshot.PayableDays != (decimal) item.PayableDays ||
		snapshot.ProrationFactor != (decimal) item.ProrationFactor ||
		snapshot.DayCalculationMode != item.DayCalculationMode ||
		snapshot.PayrollPolicyId != item.PayrollPolicyId ||
		snapshot.PayrollPolicyVersion != item.PayrollPolicyVersion ||
		snapshot.AttendancePolicyId != item.AttendancePolicyId ||
		snapshot.AttendancePolicyVersion != item.AttendancePolicyVersion ||
		snapshot.WorkCalendarPolicyId != item.WorkCalendarPolicyId ||
		snapshot.WorkCalendarPolicyVersion != item.WorkCalendarPolicyVersion ||
		snapshot.BasisDays != (decimal) item.BasisDays ||
		snapshot.PayableUnits != (decimal) item.PayableUnits ||
		snapshot.IssueCodesJson != issuesJson ||
		snapshot.AttendancePolicyWarningsJson != attendancePolicyWarningsJson ||
		snapshot.EarningComponentsJson != earningsJson ||
		snapshot.DeductionComponentsJson != deductionsJson ||
		snapshot.EmployerContributionsJson != employerContributionsJson ||
		snapshot.ProvidentFundRuleId != item.ProvidentFundRuleId ||
		snapshot.ProvidentFundRuleVersion != item.ProvidentFundRuleVersion ||
		snapshot.ProfessionalTaxRuleId != item.ProfessionalTaxRuleId ||
		snapshot.ProfessionalTaxRuleVersion != item.ProfessionalTaxRuleVersion ||
		snapshot.EsiCalculationDetailsJson != item.EsiCalculationDetailsJson ||
		snapshot.PfEligibilityDetailsJson != item.PfEligibilityDetailsJson ||
		snapshot.StatutoryApplicationJson != item.StatutoryApplicationJson ||
		snapshot.LeaveUnitsByTypeJson != item.LeaveUnitsByTypeJson ||
		snapshot.EsiConfigurationId != item.EsiConfigurationId ||
		snapshot.EmployeeStateInsuranceRuleId != item.EmployeeStateInsuranceRuleId ||
		snapshot.EmployeeStateInsuranceRuleVersion != item.EmployeeStateInsuranceRuleVersion ||
		snapshot.EmployeeStateInsuranceWages != (decimal) item.EmployeeStateInsuranceWages ||
		snapshot.EmployeeStateInsuranceGovernmentContribution != (decimal) item.EmployeeStateInsuranceGovernmentContribution ||
		snapshot.EmployeeStateInsuranceCoverageDecision != item.EmployeeStateInsuranceCoverageDecision ||
		snapshot.EmployeeStateInsuranceNumber != item.EmployeeStateInsuranceNumber ||
		snapshot.EmployeeStateInsuranceContributionPeriodStart != item.EmployeeStateInsuranceContributionPeriodStart ||
		snapshot.EmployeeStateInsuranceContributionPeriodEnd != item.EmployeeStateInsuranceContributionPeriodEnd ||
		snapshot.PayrollAdjustmentsJson != adjustmentsJson;

	private static decimal? ToNullableDecimal(double? value) => value.HasValue ? (decimal) value.Value : null;

	public static void ApplySnapshotValues(
		PayrollRunItemSnapshot snapshot,
		RunPayrollItem item,
		string issuesJson,
		string attendancePolicyWarningsJson,
		string earningsJson,
		string deductionsJson,
		string employerContributionsJson,
		string adjustmentsJson)
	{
		snapshot.IsLocked = item.IsLocked;
		snapshot.ReviewStatus = item.ReviewStatus;
		snapshot.ReviewedByUserId = item.ReviewedByUserId;
		snapshot.ReviewedAt = item.ReviewedAt;
		snapshot.EmployeeName = item.EmployeeName;
		snapshot.EmployeeIdentifier = item.EmployeeIdentifier;
		snapshot.IsTeaching = item.IsTeaching;
		SalaryProtectionSnapshot.Write(snapshot, item.SalaryProtection);
		snapshot.BasicSalary = (decimal) item.BasicSalary;
		snapshot.GrossSalary = (decimal) item.GrossSalary;
		snapshot.FullGrossSalary = (decimal) item.FullGrossSalary;
		snapshot.TotalDeduction = (decimal) item.TotalDeduction;
		snapshot.EmployerContributionTotal = (decimal) item.EmployerContributionTotal;
		snapshot.EmployerCost = (decimal) item.EmployerCost;
		snapshot.CompensationRevisionId = item.CompensationRevisionId;
		snapshot.CompensationRevisionNumber = item.CompensationRevisionNumber;
		snapshot.CompensationSalaryBasis = item.CompensationSalaryBasis;
		snapshot.CompensationProtectionPolicy = item.CompensationProtectionPolicy;
		snapshot.CompensationQuotedAmount = item.CompensationQuotedAmount.HasValue ? (decimal) item.CompensationQuotedAmount.Value : null;
		snapshot.CompensationProtectedAmount = item.CompensationProtectedAmount.HasValue ? (decimal) item.CompensationProtectedAmount.Value : null;
		snapshot.CompensationNormalizedProtectedAmount = item.CompensationNormalizedProtectedAmount.HasValue ? (decimal) item.CompensationNormalizedProtectedAmount.Value : null;
		snapshot.CompensationTargetDifference = item.CompensationTargetDifference.HasValue ? (decimal) item.CompensationTargetDifference.Value : null;
		snapshot.NetPay = (decimal) item.NetPay;
		snapshot.PreviousMonthNetPay = item.PreviousMonthNetPay.HasValue ? (decimal) item.PreviousMonthNetPay.Value : null;
		snapshot.NetPayDelta = item.NetPayDelta.HasValue ? (decimal) item.NetPayDelta.Value : null;
		snapshot.NetPayDeltaPercent = item.NetPayDeltaPercent.HasValue ? (decimal) item.NetPayDeltaPercent.Value : null;
		snapshot.IssueCodesJson = issuesJson;
		snapshot.RegisterIssueCodes = item.IssueCodes?.ToArray() ?? [];
		snapshot.PresentDays = (decimal) item.PresentDays;
		snapshot.HalfWorkingDays = (decimal) item.HalfWorkingDays;
		snapshot.TotalWorkingDays = (decimal) item.TotalWorkingDays;
		snapshot.PayableDays = (decimal) item.PayableDays;
		snapshot.ProrationFactor = (decimal) item.ProrationFactor;
		snapshot.DayCalculationMode = item.DayCalculationMode;
		snapshot.UsedDefaultDayCalculation = item.UsedDefaultDayCalculation;
		snapshot.PayrollPolicyId = item.PayrollPolicyId;
		snapshot.PayrollPolicyVersion = item.PayrollPolicyVersion;
		snapshot.AttendancePolicyId = item.AttendancePolicyId;
		snapshot.AttendancePolicyVersion = item.AttendancePolicyVersion;
		snapshot.WorkCalendarPolicyId = item.WorkCalendarPolicyId;
		snapshot.WorkCalendarPolicyVersion = item.WorkCalendarPolicyVersion;
		snapshot.HolidayImpactJson = item.HolidayImpactJson;
		snapshot.BasisDays = (decimal) item.BasisDays;
		snapshot.PayableUnits = (decimal) item.PayableUnits;
		snapshot.PayrollAttendanceSource = item.PayrollAttendanceSource;
		snapshot.AttendancePolicyWarningsJson = attendancePolicyWarningsJson;
		snapshot.EarningComponentsJson = earningsJson;
		snapshot.DeductionComponentsJson = deductionsJson;
		snapshot.EmployerContributionsJson = employerContributionsJson;
		snapshot.ProvidentFundRuleId = item.ProvidentFundRuleId;
		snapshot.ProvidentFundRuleVersion = item.ProvidentFundRuleVersion;
		snapshot.ProfessionalTaxRuleId = item.ProfessionalTaxRuleId;
		snapshot.ProfessionalTaxRuleVersion = item.ProfessionalTaxRuleVersion;
		snapshot.EsiCalculationDetailsJson = item.EsiCalculationDetailsJson;
		snapshot.PfEligibilityDetailsJson = item.PfEligibilityDetailsJson;
		snapshot.StatutoryApplicationJson = item.StatutoryApplicationJson;
		snapshot.LeaveUnitsByTypeJson = item.LeaveUnitsByTypeJson;
		snapshot.EsiConfigurationId = item.EsiConfigurationId;
		snapshot.EmployeeStateInsuranceRuleId = item.EmployeeStateInsuranceRuleId;
		snapshot.EmployeeStateInsuranceRuleVersion = item.EmployeeStateInsuranceRuleVersion;
		snapshot.EmployeeStateInsuranceWages = (decimal) item.EmployeeStateInsuranceWages;
		snapshot.EmployeeStateInsuranceGovernmentContribution = (decimal) item.EmployeeStateInsuranceGovernmentContribution;
		snapshot.EmployeeStateInsuranceCoverageDecision = item.EmployeeStateInsuranceCoverageDecision;
		snapshot.EmployeeStateInsuranceNumber = item.EmployeeStateInsuranceNumber;
		snapshot.EmployeeStateInsuranceContributionPeriodStart = item.EmployeeStateInsuranceContributionPeriodStart;
		snapshot.EmployeeStateInsuranceContributionPeriodEnd = item.EmployeeStateInsuranceContributionPeriodEnd;
		snapshot.PayrollAdjustmentsJson = adjustmentsJson;
	}
}
