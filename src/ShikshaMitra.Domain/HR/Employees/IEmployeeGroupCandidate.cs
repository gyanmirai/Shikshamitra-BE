using System;
using ShikshaMitra.Common;

namespace ShikshaMitra.HR.Employees;

public interface IEmployeeGroupCandidate
{
	Guid Id { get; }
	Guid RoleId { get; }
	string? Department { get; }
	EmployeeGroupType? EmployeeGroup { get; }
	string EmployeeName { get; }
	GenderType? GenderType { get; }
}
