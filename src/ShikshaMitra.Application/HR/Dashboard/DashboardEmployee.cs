using System;
using System.Linq;
using System.Linq.Expressions;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.HR.Dashboard;

internal sealed record DashboardEmployee(
	Guid Id, string EmployeeCode, string? FirstName, string? MiddleName, string? LastName,
	Guid RoleId, string? Department, EmployeeGroupType? EmployeeGroup, GenderType? GenderType,
	DateOnly? DateOfJoining, DateTime CreationTime, EmployeeStatusType? EmployeeStatusType,
	DateOnly? StatusEffectiveDate, DateTimeOffset? StatusLastChangedAt = null, DateOnly? FinalPayMonth = null) : IEmployeeGroupCandidate
{
	public string EmployeeName => string.Join(" ", new[] { FirstName, LastName }.Where(x => !string.IsNullOrWhiteSpace(x)));

	internal static readonly Expression<Func<Employee, DashboardEmployee>> Projection = employee => new(
		employee.Id, employee.EmployeeCode, employee.FirstName, employee.MiddleName, employee.LastName,
		employee.RoleId, employee.Department, employee.EmployeeGroup, employee.GenderType,
		employee.DateOfJoining, employee.CreationTime, employee.EmployeeStatusType, employee.StatusEffectiveDate,
		employee.StatusLastChangedAt, employee.FinalPayMonth);

	internal bool IsEligible(DateOnly from, DateOnly through) =>
		(DateOfJoining ?? DateOnly.FromDateTime(CreationTime)) <= through &&
		EmployeeLifecycleEligibility.IsAttendanceEligibleOnDate(EmployeeStatusType, StatusEffectiveDate, from);

	internal bool IsPaidIn(DateOnly monthStart, DateOnly monthEnd) => EmployeeLifecycleEligibility.IsEligibleForPayrollMonth(
		DateOfJoining, CreationTime, EmployeeStatusType, StatusEffectiveDate, StatusLastChangedAt, FinalPayMonth, monthStart, monthEnd);
}
