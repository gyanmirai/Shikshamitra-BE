using System;
using System.Collections.Generic;
using FluentValidation;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollRunReviewRequest
{
	public Guid PreviewRunId { get; set; }
	public Guid? OperationId { get; set; }
	public string Month { get; set; } = string.Empty;
	public Guid? AcademicYearId { get; set; }
	public List<Guid> EmployeeIds { get; set; } = new();
}

public class PayrollRunReviewRequestValidator : AbstractValidator<PayrollRunReviewRequest>
{
	public PayrollRunReviewRequestValidator()
	{
		RuleFor(x => x.PreviewRunId).NotEmpty();
		RuleFor(x => x.Month).NotEmpty().MaximumLength(30);
		RuleFor(x => x.EmployeeIds).Must(ids => ids is { Count: > 0 and <= 500 })
			.WithMessage("Select between 1 and 500 employees.");
		RuleForEach(x => x.EmployeeIds).NotEmpty();
	}
}
