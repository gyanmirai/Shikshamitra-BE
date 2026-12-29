using System;
using System.Text.Json.Serialization;
using FluentValidation;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public sealed record PayrollAdjustmentEarningOption(Guid Id, string Name);

public class PayrollAdjustmentDto
{
	public Guid? EarningComponentId { get; set; }
	public Guid Id { get; set; }
	public string MonthYear { get; set; } = string.Empty;
	public Guid EmployeeId { get; set; }
	public string Name { get; set; } = string.Empty;
	public decimal Amount { get; set; }
	public bool IsEarning { get; set; }
	public string Reason { get; set; } = string.Empty;
	public string? Description { get; set; }
	public string? SourceType { get; set; }
	public Guid? SourceId { get; set; }
	public bool IsSystemGenerated { get; set; }
	public DateTime? CreationTime { get; set; }
	public Guid? CreatorId { get; set; }
}

public sealed record SalaryTdsInput(
	[property: JsonRequired] decimal AnnualSalary,
	[property: JsonRequired] decimal PriorWithholding,
	[property: JsonRequired] bool ConfirmedResidentSalaryOnly,
	[property: JsonRequired] Guid RuleId);

public sealed record SalaryTdsPreviewRequest(string Month,
	[property: JsonRequired] decimal AnnualSalary, [property: JsonRequired] decimal PriorWithholding);

public sealed class SalaryTdsPreviewRequestValidator : AbstractValidator<SalaryTdsPreviewRequest>
{
	public SalaryTdsPreviewRequestValidator()
	{
		RuleFor(x => x.Month).NotEmpty().MaximumLength(7);
		RuleFor(x => x.AnnualSalary).GreaterThan(0);
		RuleFor(x => x.PriorWithholding).GreaterThanOrEqualTo(0);
	}
}

public sealed record SalaryTdsPreview(string Status, Guid? RuleId = null, decimal? AnnualTax = null,
	int? RemainingMonths = null, decimal? MonthlyTax = null);

public class PayrollAdjustmentRequest
{
	public bool IsManualSalaryTds { get; set; }
	[Volo.Abp.Auditing.DisableAuditing]
	public SalaryTdsInput? SalaryTds { get; set; }
	public Guid? EarningComponentId { get; set; }
	public string Month { get; set; } = string.Empty;
	public Guid? AcademicYearId { get; set; }
	public Guid EmployeeId { get; set; }
	public string Name { get; set; } = string.Empty;
	public decimal Amount { get; set; }
	public bool IsEarning { get; set; }
	public string Reason { get; set; } = string.Empty;
	public string? Description { get; set; }
}

public class PayrollAdjustmentRequestValidator : AbstractValidator<PayrollAdjustmentRequest>
{
	public PayrollAdjustmentRequestValidator()
	{
		RuleFor(x => x.Month).NotEmpty().MaximumLength(30);
		RuleFor(x => x.EmployeeId).NotEmpty();
		RuleFor(x => x.Amount).GreaterThan(0m).PrecisionScale(18, 2, true);
		RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
		RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
		RuleFor(x => x.Description).MaximumLength(1000);
	}
}
