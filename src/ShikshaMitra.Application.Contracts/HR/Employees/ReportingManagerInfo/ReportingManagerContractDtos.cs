using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

using FluentValidation;

namespace ShikshaMitra.HR.Employees.ReportingManagerInfo;

public class ReportingManagerRequest
{
	public string? ReportingManagerId { get; set; }
	public string ReportingManagerKind { get; set; } = "Employee";
}

public class ReportingManagerRequestValidator : FluentValidation.AbstractValidator<ReportingManagerRequest>
{
	public ReportingManagerRequestValidator()
	{
		RuleFor(x => x.ReportingManagerKind).Must(kind => kind is "Employee" or "TenantAdministrator");
		RuleFor(x => x.ReportingManagerId)
			.NotEmpty()
			.Must(value => Guid.TryParse(value, out var id) && id != Guid.Empty)
			.WithMessage("Reporting manager is required.");
	}
}

public class ReportingManagerResponse
{
	[Required]
	public Guid EmployeeId { get; set; }

	public ManagerInfo? ReportingManager { get; set; }
}

public class EmployeesUnderManagerResponse
{
	[Required]
	public ManagerInfo Manager { get; set; } = null!;

	[Required]
	public List<ManagerEmployeeInfo> Employees { get; set; } = new();
}

public class ManagerInfo
{
	public string Kind { get; set; } = "Employee";
	public string? Email { get; set; }
	public int? Status { get; set; }
	[Required]
	public Guid Id { get; set; }

	[Required]
	public string EmployeeIdentifier { get; set; } = string.Empty;

	[Required]
	public string FullName { get; set; } = string.Empty;

	[Required]
	public string Designation { get; set; } = string.Empty;
}

public class ManagerEmployeeInfo
{
	[Required]
	public Guid Id { get; set; }

	[Required]
	public string EmployeeIdentifier { get; set; } = string.Empty;

	[Required]
	public string FullName { get; set; } = string.Empty;

	[Required]
	public string Designation { get; set; } = string.Empty;
}
