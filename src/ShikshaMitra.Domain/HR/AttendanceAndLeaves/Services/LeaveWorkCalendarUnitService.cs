using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Policies;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class LeaveWorkCalendarUnitService(
	HrPolicyResolver hrPolicyResolver,
	PayrollCalendarResolver payrollCalendarResolver,
	WorkCalendarHolidayResolver holidayResolver) : DomainService
{
	private Dictionary<string, object>? batch;
	public IDisposable BeginReadBatch(IEnumerable<Employee>? employees = null)
	{
		var policyBatch = employees == null ? null : hrPolicyResolver.BeginReadBatch(employees, restrictAssignmentsToPage: true);
		var previous = batch;
		batch = new();
		return new Volo.Abp.DisposeAction(() =>
		{
			batch = previous;
			policyBatch?.Dispose();
		});
	}
	private async Task<T> ReadAsync<T>(string key, Func<Task<T>> read)
	{
		if (batch?.TryGetValue(key, out var value) == true) return (T) value;
		var result = await read(); if (batch != null) batch[key] = result!; return result;
	}
	public async Task<decimal> CalculateUnitsAsync(
		Guid employeeId,
		DateTime startDate,
		DateTime endDate,
		bool halfDay,
		Guid? academicYearId = null,
		CancellationToken cancellationToken = default)
	{
		if (halfDay && startDate.Date != endDate.Date)
		{
			return 0m;
		}

		var scheduled = await GetWorkingUnitsAsync(employeeId, startDate, endDate, academicYearId, cancellationToken);
		return scheduled.Values.Sum(unit => GetLeaveUnits(unit, halfDay));
	}

	/// <summary>How much of a working day a leave takes. Half-day leave on a half working day takes all of it.</summary>
	public static decimal GetLeaveUnits(decimal workingUnit, bool halfDay) => halfDay ? Math.Min(0.5m, workingUnit) : workingUnit;

	/// <summary>The working days payroll schedules for this person in the range, with the size of each day.</summary>
	public async Task<Dictionary<DateOnly, decimal>> GetWorkingUnitsAsync(
		Guid employeeId,
		DateTime startDate,
		DateTime endDate,
		Guid? academicYearId = null,
		CancellationToken cancellationToken = default)
	{
		var scheduled = new Dictionary<DateOnly, decimal>();
		if (startDate.Date > endDate.Date)
		{
			return scheduled;
		}

		var cursor = new DateTime(startDate.Year, startDate.Month, 1);
		var lastMonth = new DateTime(endDate.Year, endDate.Month, 1);
		while (cursor <= lastMonth)
		{
			var year = cursor.Year;
			var month = cursor.Month;
			var calendar = await ReadAsync($"calendar:{year}:{month}:{academicYearId}", () => payrollCalendarResolver.ResolveAsync(year, month, academicYearId, cancellationToken));
			var resolvedPolicies = await hrPolicyResolver.ResolveAsync(
				employeeId,
				PayrollRunRules.GetPayrollPolicyResolutionDate(year, month),
				calendar.AcademicYearId,
				cancellationToken);

			var workCalendarHolidays = await ReadAsync($"holidays:{resolvedPolicies.PayrollWorkCalendarPolicy.Id}:{year}:{month}", () => GetIncludedWorkCalendarHolidaysAsync(
				resolvedPolicies.PayrollWorkCalendarPolicy.Id,
				year,
				month,
				cancellationToken));
			var workingUnits = PayrollMonthCalendar.BuildWorkingUnitsByDate(
				year,
				month,
				workCalendarHolidays,
				resolvedPolicies.PayrollPolicy.SaturdayWorkPolicy,
				resolvedPolicies.PayrollPolicy.GetHolidayOverrides(),
				resolvedPolicies.PayrollWorkCalendarPolicy);

			foreach (var (date, workingUnit) in workingUnits)
			{
				var dateTime = date.ToDateTime(TimeOnly.MinValue);
				if (dateTime < startDate.Date || dateTime > endDate.Date || workingUnit <= 0m)
				{
					continue;
				}

				scheduled[date] = workingUnit;
			}

			cursor = cursor.AddMonths(1);
		}

		return scheduled;
	}

	private Task<List<Holiday>> GetIncludedWorkCalendarHolidaysAsync(
		Guid workCalendarPolicyId,
		int year,
		int month,
		CancellationToken cancellationToken)
		=> holidayResolver.GetIncludedAsync(workCalendarPolicyId, year, month, cancellationToken);
}
