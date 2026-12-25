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
		snapshot.BasicSalary != item.BasicSalary ||
		snapshot.GrossSalary != item.GrossSalary ||
		snapshot.FullGrossSalary != item.FullGrossSalary ||
		snapshot.TotalDeduction != item.TotalDeduction ||
		snapshot.EmployerContributionTotal != item.EmployerContributionTotal ||
		snapshot.EmployerCost != item.EmployerCost ||
		snapshot.CompensationRevisionId != item.CompensationRevisionId ||
		snapshot.CompensationRevisionNumber != item.CompensationRevisionNumber ||
		snapshot.CompensationSalaryBasis != item.CompensationSalaryBasis ||
		snapshot.CompensationProtectionPolicy != item.CompensationProtectionPolicy ||
		snapshot.CompensationQuotedAmount != item.CompensationQuotedAmount ||
		snapshot.CompensationProtectedAmount != item.CompensationProtectedAmount ||
		snapshot.CompensationNormalizedProtectedAmount != item.CompensationNormalizedProtectedAmount ||
		snapshot.CompensationTargetDifference != item.CompensationTargetDifference ||
		snapshot.NetPay != item.NetPay ||
		snapshot.PresentDays != item.PresentDays ||
		snapshot.HalfWorkingDays != item.HalfWorkingDays ||
		snapshot.TotalWorkingDays != item.TotalWorkingDays ||
		snapshot.PayableDays != item.PayableDays ||
		snapshot.ProrationFactor != item.ProrationFactor ||
		snapshot.LastEmploymentDay != item.LastEmploymentDay ||
		snapshot.DayCalculationMode != item.DayCalculationMode ||
		snapshot.PayrollPolicyId != item.PayrollPolicyId ||
		snapshot.PayrollPolicyVersion != item.PayrollPolicyVersion ||
		snapshot.AttendancePolicyId != item.AttendancePolicyId ||
		snapshot.AttendancePolicyVersion != item.AttendancePolicyVersion ||
		snapshot.WorkCalendarPolicyId != item.WorkCalendarPolicyId ||
		snapshot.WorkCalendarPolicyVersion != item.WorkCalendarPolicyVersion ||
		snapshot.BasisDays != item.BasisDays ||
		snapshot.PayableUnits != item.PayableUnits ||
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
		snapshot.EmployeeStateInsuranceWages != item.EmployeeStateInsuranceWages ||
		snapshot.EmployeeStateInsuranceGovernmentContribution != item.EmployeeStateInsuranceGovernmentContribution ||
		snapshot.EmployeeStateInsuranceCoverageDecision != item.EmployeeStateInsuranceCoverageDecision ||
		snapshot.EmployeeStateInsuranceNumber != item.EmployeeStateInsuranceNumber ||
		snapshot.EmployeeStateInsuranceContributionPeriodStart != item.EmployeeStateInsuranceContributionPeriodStart ||
		snapshot.EmployeeStateInsuranceContributionPeriodEnd != item.EmployeeStateInsuranceContributionPeriodEnd ||
		snapshot.PayrollAdjustmentsJson != adjustmentsJson;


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
		snapshot.BasicSalary = item.BasicSalary;
		snapshot.GrossSalary = item.GrossSalary;
		snapshot.FullGrossSalary = item.FullGrossSalary;
		snapshot.TotalDeduction = item.TotalDeduction;
		snapshot.EmployerContributionTotal = item.EmployerContributionTotal;
		snapshot.EmployerCost = item.EmployerCost;
		snapshot.CompensationRevisionId = item.CompensationRevisionId;
		snapshot.CompensationRevisionNumber = item.CompensationRevisionNumber;
		snapshot.CompensationSalaryBasis = item.CompensationSalaryBasis;
		snapshot.CompensationProtectionPolicy = item.CompensationProtectionPolicy;
		snapshot.CompensationQuotedAmount = item.CompensationQuotedAmount;
		snapshot.CompensationProtectedAmount = item.CompensationProtectedAmount;
		snapshot.CompensationNormalizedProtectedAmount = item.CompensationNormalizedProtectedAmount;
		snapshot.CompensationTargetDifference = item.CompensationTargetDifference;
		snapshot.NetPay = item.NetPay;
		snapshot.PreviousMonthNetPay = item.PreviousMonthNetPay;
		snapshot.NetPayDelta = item.NetPayDelta;
		snapshot.NetPayDeltaPercent = item.NetPayDeltaPercent;
		snapshot.IssueCodesJson = issuesJson;
		snapshot.RegisterIssueCodes = item.IssueCodes?.ToArray() ?? [];
		snapshot.PresentDays = item.PresentDays;
		snapshot.HalfWorkingDays = item.HalfWorkingDays;
		snapshot.TotalWorkingDays = item.TotalWorkingDays;
		snapshot.PayableDays = item.PayableDays;
		snapshot.ProrationFactor = item.ProrationFactor;
		snapshot.LastEmploymentDay = item.LastEmploymentDay;
		snapshot.DayCalculationMode = item.DayCalculationMode;
		snapshot.UsedDefaultDayCalculation = item.UsedDefaultDayCalculation;
		snapshot.PayrollPolicyId = item.PayrollPolicyId;
		snapshot.PayrollPolicyVersion = item.PayrollPolicyVersion;
		snapshot.AttendancePolicyId = item.AttendancePolicyId;
		snapshot.AttendancePolicyVersion = item.AttendancePolicyVersion;
		snapshot.WorkCalendarPolicyId = item.WorkCalendarPolicyId;
		snapshot.WorkCalendarPolicyVersion = item.WorkCalendarPolicyVersion;
		snapshot.HolidayImpactJson = item.HolidayImpactJson;
		snapshot.BasisDays = item.BasisDays;
		snapshot.PayableUnits = item.PayableUnits;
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
		snapshot.EmployeeStateInsuranceWages = item.EmployeeStateInsuranceWages;
		snapshot.EmployeeStateInsuranceGovernmentContribution = item.EmployeeStateInsuranceGovernmentContribution;
		snapshot.EmployeeStateInsuranceCoverageDecision = item.EmployeeStateInsuranceCoverageDecision;
		snapshot.EmployeeStateInsuranceNumber = item.EmployeeStateInsuranceNumber;
		snapshot.EmployeeStateInsuranceContributionPeriodStart = item.EmployeeStateInsuranceContributionPeriodStart;
		snapshot.EmployeeStateInsuranceContributionPeriodEnd = item.EmployeeStateInsuranceContributionPeriodEnd;
		snapshot.PayrollAdjustmentsJson = adjustmentsJson;
	}
}
