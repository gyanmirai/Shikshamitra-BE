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
	public decimal TotalEarnings => Math.Round(NetPay + TotalDeduction, 2, MidpointRounding.AwayFromZero);
	public decimal AdditionalEarnings => Math.Round(TotalEarnings - GrossSalary, 2, MidpointRounding.AwayFromZero);
	public Guid EmployeeId { get; set; }

	// Populated only for consolidated approval details. Keep stored payroll evidence unchanged.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public Guid? ReviewSectionId { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? ReviewSectionName { get; set; }
	public DateOnly? LastEmploymentDay { get; set; }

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

	public decimal BasicSalary { get; set; }

	public decimal GrossSalary { get; set; }

	public decimal FullGrossSalary { get; set; }

	public decimal TotalDeduction { get; set; }
	public decimal EmployerContributionTotal { get; set; }
	public decimal EmployerCost { get; set; }
	public ShikshaMitra.HR.Payroll.Templates.SalaryProtectionResult? SalaryProtection { get; set; }
	public Guid? CompensationRevisionId { get; set; }
	public int? CompensationRevisionNumber { get; set; }
	public string? CompensationSalaryBasis { get; set; }
	public string? CompensationProtectionPolicy { get; set; }
	public decimal? CompensationQuotedAmount { get; set; }
	public decimal? CompensationProtectedAmount { get; set; }
	public decimal? CompensationNormalizedProtectedAmount { get; set; }
	public decimal? CompensationTargetDifference { get; set; }

	public decimal NetPay { get; set; }

	public decimal? PreviousMonthNetPay { get; set; }

	public decimal? NetPayDelta { get; set; }

	public decimal? NetPayDeltaPercent { get; set; }

	public List<string> IssueCodes { get; set; } = new();

	public decimal PresentDays { get; set; }

	public decimal HalfWorkingDays { get; set; }

	public decimal TotalWorkingDays { get; set; }

	public decimal PayableDays { get; set; }

	public decimal ProrationFactor { get; set; }

	public string DayCalculationMode { get; set; } = string.Empty;

	public bool UsedDefaultDayCalculation { get; set; }

	public Guid? PayrollPolicyId { get; set; }
	public int? PayrollPolicyVersion { get; set; }
	public Guid? AttendancePolicyId { get; set; }
	public int? AttendancePolicyVersion { get; set; }
	public Guid? WorkCalendarPolicyId { get; set; }
	public int? WorkCalendarPolicyVersion { get; set; }
	public string HolidayImpactJson { get; set; } = "[]";
	public decimal BasisDays { get; set; }
	public decimal PayableUnits { get; set; }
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
	public decimal EmployeeStateInsuranceWages { get; set; }
	public decimal EmployeeStateInsuranceGovernmentContribution { get; set; }
	public string? EmployeeStateInsuranceCoverageDecision { get; set; }
	public string? EmployeeStateInsuranceNumber { get; set; }
	public DateTime? EmployeeStateInsuranceContributionPeriodStart { get; set; }
	public DateTime? EmployeeStateInsuranceContributionPeriodEnd { get; set; }

	public List<PayrollAdjustmentDto> PayrollAdjustments { get; set; } = new();
}
