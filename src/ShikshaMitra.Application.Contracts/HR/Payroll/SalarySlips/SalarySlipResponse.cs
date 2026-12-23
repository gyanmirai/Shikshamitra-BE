using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public class SalarySlipResponse
{
	public Guid? DocumentId { get; set; }
	public int? DocumentRevision { get; set; }
	public decimal? FullGrossSalary { get; set; }
	public decimal GrossSalary { get; set; }
	public decimal AdditionalEarnings { get; set; }
    [Required]
    public Guid EmployeeId { get; set; }

    public string? EmployeeName { get; set; }

    public string? EmployeeCode { get; set; }

    public string? Department { get; set; }

    public string? Designation { get; set; }

    public DateOnly? DateOfJoining { get; set; }

    public string? SlipNumber { get; set; }

    public string? Status { get; set; }

    [Required]
    [RegularExpression(@"^[A-Z]+-\d{4}$", ErrorMessage = "MonthYear must be in MMMM-YYYY format (e.g., JANUARY-2025)")]
    public string MonthYear { get; set; } = string.Empty;

    [Required]
    [Range(typeof(decimal), "0", "79228162514264337593543950335")]
    public decimal TotalEarning { get; set; }

    [Required]
    [Range(typeof(decimal), "0", "79228162514264337593543950335")]
    public decimal TotalDeduction { get; set; }

    [Required]
    [Range(typeof(decimal), "0", "79228162514264337593543950335")]
    public decimal NetPay { get; set; }

    public decimal NetSalary { get; set; }

    public string? NetPayInWords { get; set; }

    [Required]
    [MinLength(1, ErrorMessage = "At least one earning component is required")]
    public List<SalaryComponent> Earnings { get; set; } = new();

    [Required]
    public List<SalaryComponent> Deductions { get; set; } = new();

    [Required]
    public DateTime GeneratedAt { get; set; }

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

    public Guid? EsiConfigurationId { get; set; }
	public Guid? EmployeeStateInsuranceRuleId { get; set; }
    public int? EmployeeStateInsuranceRuleVersion { get; set; }
    public decimal EmployeeStateInsuranceWages { get; set; }
    public string? EmployeeStateInsuranceCoverageDecision { get; set; }
    public string? EmployeeStateInsuranceNumber { get; set; }
    public DateTime? EmployeeStateInsuranceContributionPeriodStart { get; set; }
    public DateTime? EmployeeStateInsuranceContributionPeriodEnd { get; set; }

    public string? Remarks { get; set; }
}

public class SalaryComponent
{
    [Required]
    [StringLength(100, MinimumLength = 2)]
    public string Name { get; set; } = string.Empty;

    [StringLength(255)]
    public string? Description { get; set; }

    [Required]
    [Range(typeof(decimal), "0", "79228162514264337593543950335")]
    public decimal Amount { get; set; }

    [Required]
    public bool IsFixed { get; set; }

    [Required]
    public bool IsTemp { get; set; }

    [Required]
    public string ComponentType { get; set; } = string.Empty;

    public string? DependOn { get; set; }
}
