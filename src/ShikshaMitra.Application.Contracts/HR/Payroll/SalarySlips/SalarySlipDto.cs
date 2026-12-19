using System;
using System.Collections.Generic;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public class SalarySlipDto
{
	public FrozenSalaryDocumentPresentation? Presentation { get; set; }
	public Guid? DocumentId { get; set; }
	public int? DocumentRevision { get; set; }
	public decimal? FullGrossSalary { get; set; }
	public decimal GrossSalary { get; set; }
	public decimal? BasicSalary { get; set; }
	public Dictionary<string, decimal>? StatutoryDeductionAmounts { get; set; }
	public Dictionary<string, decimal>? LeaveUnitsByType { get; set; }
	public ShikshaMitra.HR.Payroll.Statutory.PayrollStatutoryApplication? StatutoryApplication { get; set; }
	public decimal AdditionalEarnings { get; set; }
	public Guid Id { get; set; }

	public Guid EmployeeId { get; set; }

	public string? EmployeeName { get; set; }

	public string? EmployeeCode { get; set; }

	public string? Department { get; set; }

	public string? Designation { get; set; }

	public DateOnly? DateOfJoining { get; set; }

	public string? SlipNumber { get; set; }

	public string MonthYear { get; set; } = string.Empty;

	public decimal TotalEarning { get; set; }

	public decimal TotalDeduction { get; set; }

	public decimal NetSalary { get; set; }

	public List<SalarySlipLineItemDto> Earnings { get; set; } = new();

	public List<SalarySlipLineItemDto> Deductions { get; set; } = new();
	public List<SalarySlipLineItemDto> EmployerContributions { get; set; } = new();
	public decimal EmployerContributionTotal { get; set; }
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
	public ShikshaMitra.HR.Payroll.Templates.SalaryProtectionResult? SalaryProtection { get; set; }
	public Guid? CompensationRevisionId { get; set; }
	public int? CompensationRevisionNumber { get; set; }
	public string? CompensationSalaryBasis { get; set; }
	public string? CompensationProtectionPolicy { get; set; }
	public decimal? CompensationQuotedAmount { get; set; }
	public decimal? CompensationProtectedAmount { get; set; }
	public decimal? CompensationNormalizedProtectedAmount { get; set; }
	public decimal? CompensationTargetDifference { get; set; }

	public SalarySlipStatus Status { get; set; }

	public string? Remarks { get; set; }

	public DateTime ProcessedDate { get; set; }

	public decimal? PayrollBasisDays { get; set; }

	public decimal? PayableDays { get; set; }

	public decimal? PresentDays { get; set; }

	public decimal? HalfWorkingDays { get; set; }

	public decimal? LopDays { get; set; }

	public decimal? ProrationFactor { get; set; }

	public string? PayrollDayCalculationMode { get; set; }

	public string? BankName { get; set; }

	public string? MaskedAccountNumber { get; set; }

	public string? IfscCode { get; set; }

	public string? UanNumber { get; set; }

	public string? EpfNumber { get; set; }

	public string? NetPayInWords { get; set; }
}
