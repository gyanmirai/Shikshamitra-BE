using System;
using ShikshaMitra.Common;

namespace ShikshaMitra.HR.Employees;

// Attendance needs current identity, employment dates and group membership inputs.
public interface IAttendanceEmployee : IEmployeeGroupCandidate
{
	Guid? TenantId { get; }
	Guid? UserId { get; }
	string EmployeeCode { get; }
	DateOnly? DateOfJoining { get; }
	DateTime CreationTime { get; }
	EmployeeStatusType? EmployeeStatusType { get; }
	DateOnly? StatusEffectiveDate { get; }
}

public sealed record AttendanceEmployeeSnapshot(
	Guid Id, Guid? TenantId, Guid? UserId, string EmployeeCode, string? FirstName, string? LastName,
	Guid RoleId, string? Department, EmployeeGroupType? EmployeeGroup, GenderType? GenderType,
	DateOnly? DateOfJoining, DateTime CreationTime, EmployeeStatusType? EmployeeStatusType,
	DateOnly? StatusEffectiveDate) : IAttendanceEmployee
{
	public string EmployeeName => Employee.JoinNameParts(FirstName, LastName);
}
