using System.Collections.Generic;
using System;

namespace ShikshaMitra.HR.Employees.ReportingManager;

public class AssignReportingManagerDto
{
	public Guid ReportingManagerId { get; set; }
	public string ReportingManagerKind { get; set; } = "Employee";
}

public class EmployeeBasicDto
{
	public Guid Id { get; set; }
	public string Kind { get; set; } = "Employee";
	public string? Email { get; set; }
	public int? Status { get; set; }
	public string? EmployeeCode { get; set; } = string.Empty;
	public string? FullName { get; set; } = string.Empty;
	public string? Designation { get; set; }
}

public class EmployeeReportingResponseDto
{
	public Guid EmployeeId { get; set; }
	public EmployeeBasicDto? ReportingManager { get; set; }
}

public class EmployeesByManagerResponseDto
{
	public EmployeeBasicDto Manager { get; set; } = new();
	public List<EmployeeBasicDto> Employees { get; set; } = new();
}
