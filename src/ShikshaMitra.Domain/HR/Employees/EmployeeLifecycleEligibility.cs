using ShikshaMitra.Common;
using System;
using System.Linq;

namespace ShikshaMitra.HR.Employees;

public static class EmployeeLifecycleEligibility
{
	public static bool IsEmploymentCessationMonth(Employee employee, int year, int month)
	{
		if (employee.EmployeeStatusType is null or EmployeeStatusType.Active || !employee.StatusEffectiveDate.HasValue) return false;
		var start = new DateOnly(year, month, 1);
		return employee.StatusEffectiveDate.Value >= start && employee.StatusEffectiveDate.Value <= start.AddMonths(1).AddDays(-1);
	}

	/// <summary>A month after the exit that is paid only because the final dues are settled in it.</summary>
	public static bool IsFinalPayMonthAfterExit(Employee employee, int year, int month) =>
		employee.EmployeeStatusType is not (null or EmployeeStatusType.Active) &&
		employee.FinalPayMonth == new DateOnly(year, month, 1) && employee.StatusEffectiveDate < employee.FinalPayMonth;

	/// <summary>The last day to pay for when employment ended within the month or before a final pay month.</summary>
	public static DateOnly? FindLastPaidDay(Employee employee, int year, int month) =>
		IsEmploymentCessationMonth(employee, year, month) || IsFinalPayMonthAfterExit(employee, year, month)
			? employee.StatusEffectiveDate : null;

	public static IQueryable<Employee> ApplyPayrollMonthEligibility(
		this IQueryable<Employee> query,
		DateOnly monthStart,
		DateOnly monthEnd,
		bool treatNullStatusAsActive = true)
	{
		var joinedEndExclusive = monthEnd.ToDateTime(TimeOnly.MinValue).AddDays(1);
		return query.Where(employee =>
			((employee.DateOfJoining.HasValue && employee.DateOfJoining.Value <= monthEnd) ||
			 (!employee.DateOfJoining.HasValue && employee.CreationTime < joinedEndExclusive)) &&
			((!employee.EmployeeStatusType.HasValue && treatNullStatusAsActive) ||
			 employee.EmployeeStatusType == EmployeeStatusType.Active ||
			 (employee.EmployeeStatusType != EmployeeStatusType.Active &&
			  employee.StatusEffectiveDate.HasValue &&
			  (employee.StatusEffectiveDate.Value >= monthStart || employee.FinalPayMonth == monthStart))));
	}

	public static IQueryable<Employee> ApplyAttendanceDateEligibility(
		this IQueryable<Employee> query,
		DateOnly attendanceDate,
		bool treatNullStatusAsActive = true)
	{
		var attendanceDateEndExclusive = attendanceDate.ToDateTime(TimeOnly.MinValue).AddDays(1);
		return query.Where(employee =>
			((employee.DateOfJoining.HasValue && employee.DateOfJoining.Value <= attendanceDate) ||
			 (!employee.DateOfJoining.HasValue && employee.CreationTime < attendanceDateEndExclusive)) &&
			((!employee.EmployeeStatusType.HasValue && treatNullStatusAsActive) ||
			 employee.EmployeeStatusType == EmployeeStatusType.Active ||
			 (employee.EmployeeStatusType != EmployeeStatusType.Active &&
			  employee.StatusEffectiveDate.HasValue &&
			  employee.StatusEffectiveDate.Value >= attendanceDate)));
	}

	public static bool IsEligibleForPayrollMonth(
		Employee employee,
		DateOnly monthStart,
		DateOnly monthEnd,
		bool treatNullStatusAsActive = true) =>
		IsEligibleForPayrollMonth(employee.DateOfJoining, employee.CreationTime, employee.EmployeeStatusType,
			employee.StatusEffectiveDate, employee.StatusLastChangedAt, employee.FinalPayMonth, monthStart, monthEnd,
			treatNullStatusAsActive);

	public static bool IsEligibleForPayrollMonth(
		DateOnly? dateOfJoining, DateTime creationTime, EmployeeStatusType? status,
		DateOnly? statusEffectiveDate, DateTimeOffset? statusLastChangedAt, DateOnly? finalPayMonth,
		DateOnly monthStart, DateOnly monthEnd, bool treatNullStatusAsActive = true) =>
		(dateOfJoining ?? DateOnly.FromDateTime(creationTime.Date)) <= monthEnd &&
		(finalPayMonth == monthStart ||
		 IsActiveOnOrAfter(status, statusEffectiveDate, statusLastChangedAt, monthStart, treatNullStatusAsActive));

	public static bool IsAttendanceEligibleOnDate(
		EmployeeStatusType? status,
		DateOnly? statusEffectiveDate,
		DateOnly attendanceDate,
		bool treatNullStatusAsActive = true) =>
		IsAttendanceEligibleOnDate(
			status,
			statusEffectiveDate,
			statusLastChangedAt: null,
			attendanceDate,
			treatNullStatusAsActive);

	public static bool IsAttendanceEligibleOnDate(
		EmployeeStatusType? status,
		DateOnly? statusEffectiveDate,
		DateTimeOffset? statusLastChangedAt,
		DateOnly attendanceDate,
		bool treatNullStatusAsActive = true) =>
		IsActiveOnOrAfter(
			status,
			statusEffectiveDate,
			statusLastChangedAt,
			attendanceDate,
			treatNullStatusAsActive);

	public static DateOnly GetEffectiveEmploymentStartDate(Employee employee) =>
		employee.DateOfJoining ?? DateOnly.FromDateTime(employee.CreationTime.Date);

	private static bool IsActiveOnOrAfter(
		EmployeeStatusType? status,
		DateOnly? statusEffectiveDate,
		DateTimeOffset? statusLastChangedAt,
		DateOnly date,
		bool treatNullStatusAsActive)
	{
		if (!status.HasValue)
		{
			return treatNullStatusAsActive;
		}

		if (status.Value == EmployeeStatusType.Active)
		{
			return true;
		}

		if (statusEffectiveDate.HasValue)
		{
			return statusEffectiveDate.Value >= date;
		}

		return statusLastChangedAt.HasValue &&
		       DateOnly.FromDateTime(statusLastChangedAt.Value.Date) >= date;
	}
}
