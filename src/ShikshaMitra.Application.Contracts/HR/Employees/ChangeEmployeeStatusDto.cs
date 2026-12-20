using System;
using ShikshaMitra.Common;

namespace ShikshaMitra.HR.Employees;

public class ChangeEmployeeStatusDto
{
	public EmployeeStatusType EmployeeStatusType { get; set; }

	public string? Remarks { get; set; }

	public DateOnly? EffectiveDate { get; set; }
}
