using System;
using ShikshaMitra.Common;

namespace ShikshaMitra.HR.Employees;

// Policy matching only needs these values. Readers can project them without hydrating personal records.
public interface IEmployeeGroupCandidate
{
	Guid Id { get; }
	Guid RoleId { get; }
	string? Department { get; }
	EmployeeGroupType? EmployeeGroup { get; }
	string EmployeeName { get; }
	GenderType? GenderType { get; }
}
