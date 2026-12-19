using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class RunPayrollItem
{
	public string? EsiCalculationDetailsJson { get; set; }
	public string? PfEligibilityDetailsJson { get; set; }
	public string? StatutoryApplicationJson { get; set; }
	public string? LeaveUnitsByTypeJson { get; set; }
	public double TotalEarnings => Math.Round(NetPay + TotalDeduction, 2, MidpointRounding.AwayFromZero);
	public double AdditionalEarnings => Math.Round(TotalEarnings - GrossSalary, 2, MidpointRounding.AwayFromZero);
	public Guid EmployeeId { get; set; }

	public bool IsLocked { get; set; }
	public bool IsSubmitted { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool HasPendingSectionReview { get; set; }
	public bool IsIssuedWithoutRegisterDetails { get; set; }

	public string ReviewStatus { get; set; } = "PENDING";

	public Guid? ReviewedByUserId { get; set; }

	public DateTime? ReviewedAt { get; set; }

	public string EmployeeName { get; set; } = string.Empty;

	public string EmployeeIdentifier { get; set; } = string.Empty;

	public bool IsTeaching { get; set; }

	public double BasicSalary { get; set; }

	public double GrossSalary { get; set; }

	public double FullGrossSalary { get; set; }

	public double TotalDeduction { get; set; }
	public double EmployerContributionTotal { get; set; }
	public double EmployerCost { get; set; }
	public ShikshaMitra.HR.Payroll.Templates.SalaryProtectionResult? SalaryProtection { get; set; }
	public Guid? CompensationRevisionId { get; set; }
	public int? CompensationRevisionNumber { get; set; }
	public string? CompensationSalaryBasis { get; set; }
	public string? CompensationProtectionPolicy { get; set; }
	public double? CompensationQuotedAmount { get; set; }
	public double? CompensationProtectedAmount { get; set; }
	public double? CompensationNormalizedProtectedAmount { get; set; }
	public double? CompensationTargetDifference { get; set; }

	public double NetPay { get; set; }

	public double? PreviousMonthNetPay { get; set; }

	public double? NetPayDelta { get; set; }

	public double? NetPayDeltaPercent { get; set; }

	public List<string> IssueCodes { get; set; } = new();

	public double PresentDays { get; set; }

	public double HalfWorkingDays { get; set; }

	public double TotalWorkingDays { get; set; }

	public double PayableDays { get; set; }

	public double ProrationFactor { get; set; }

	public string DayCalculationMode { get; set; } = string.Empty;

	public bool UsedDefaultDayCalculation { get; set; }

	public Guid? PayrollPolicyId { get; set; }
	public int? PayrollPolicyVersion { get; set; }
	public Guid? AttendancePolicyId { get; set; }
	public int? AttendancePolicyVersion { get; set; }
	public Guid? WorkCalendarPolicyId { get; set; }
	public int? WorkCalendarPolicyVersion { get; set; }
	public string HolidayImpactJson { get; set; } = "[]";
	public double BasisDays { get; set; }
	public double PayableUnits { get; set; }
	public string PayrollAttendanceSource { get; set; } = "raw_attendance";
	public List<string> AttendancePolicyWarnings { get; set; } = new();

	public List<RunPayrollComponentItem> EarningComponents { get; set; } = new();

	public List<RunPayrollComponentItem> DeductionComponents { get; set; } = new();
	public List<RunPayrollComponentItem> EmployerContributions { get; set; } = new();
	public Guid? ProvidentFundRuleId { get; set; }
	public int? ProvidentFundRuleVersion { get; set; }
	public Guid? ProfessionalTaxRuleId { get; set; }
	public int? ProfessionalTaxRuleVersion { get; set; }
	public Guid? EsiConfigurationId { get; set; }
	public Guid? EmployeeStateInsuranceRuleId { get; set; }
	public int? EmployeeStateInsuranceRuleVersion { get; set; }
	public double EmployeeStateInsuranceWages { get; set; }
	public double EmployeeStateInsuranceGovernmentContribution { get; set; }
	public string? EmployeeStateInsuranceCoverageDecision { get; set; }
	public string? EmployeeStateInsuranceNumber { get; set; }
	public DateTime? EmployeeStateInsuranceContributionPeriodStart { get; set; }
	public DateTime? EmployeeStateInsuranceContributionPeriodEnd { get; set; }

	public List<PayrollAdjustmentDto> PayrollAdjustments { get; set; } = new();
}
