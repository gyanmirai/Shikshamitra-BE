using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Services;
using Volo.Abp;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.HR.Policies;

public partial class StaffHolidayReader
{
	/// <summary>Whether payroll expects this person at work, even if their attendance calendar has the day off.</summary>
	public async Task<bool> IsPayrollWorkingDayAsync(Guid employeeId, DateOnly date) =>
		(await ReadPayrollMonthAsync(employeeId, date.Year, date.Month, []))?.IsWorkingDay(date) == true;

	/// <summary>
	/// Finds the days that payroll still schedules among days that the attendance calendar has off.
	/// For batch reads that resolve attendance calendars themselves, so that they share the payroll half of this rule.
	/// </summary>
	public async Task<HashSet<(Guid EmployeeId, DateOnly Date)>> ReadPayrollWorkingDaysAsync(
		IReadOnlyCollection<(IEmployeeGroupCandidate Person, DateOnly Date)> daysOff)
	{
		var result = new HashSet<(Guid EmployeeId, DateOnly Date)>();
		if (daysOff.Count == 0) return result;
		using var policyReads = Policies.BeginReadBatch(
			daysOff.Select(day => day.Person).DistinctBy(person => person.Id), restrictAssignmentsToPage: true);
		var payrollMonths = new Dictionary<(Guid Calendar, Guid Policy, int Year, int Month), PayrollMonth>();
		foreach (var month in daysOff.GroupBy(day => (day.Person.Id, day.Date.Year, day.Date.Month)))
		{
			var payroll = await ReadPayrollMonthAsync(month.Key.Id, month.Key.Year, month.Key.Month, payrollMonths);
			if (payroll is null) continue;
			result.UnionWith(month.Where(day => payroll.IsWorkingDay(day.Date)).Select(day => (day.Person.Id, day.Date)));
		}
		return result;
	}

	private sealed record PayrollMonth(Dictionary<DateOnly, decimal> WorkingUnits, Dictionary<DateOnly, string> HolidayNames)
	{
		internal bool IsWorkingDay(DateOnly date) => WorkingUnits.GetValueOrDefault(date) > 0m;
	}

	// A calendar can serve both attendance and payroll, even across several months.
	// Keep the resolved rows inside this register read only.
	private sealed class RegisterHolidays(HrAttendanceWorkCalendarResolver attendance, WorkCalendarHolidayResolver holidays)
	{
		private readonly Dictionary<Guid, List<WorkCalendarHoliday>> rows = [];
		public HrAttendanceWorkCalendarResolver Attendance { get; } = attendance;

		public async Task<List<WorkCalendarHoliday>> RowsAsync(WorkCalendarPolicy calendar)
		{
			if (!rows.TryGetValue(calendar.Id, out var value))
				rows.Add(calendar.Id, value = await holidays.GetAsync(calendar.AcademicYearId, calendar));
			return value;
		}
	}

	private async Task<PayrollMonth?> ReadPayrollMonthAsync(Guid employeeId, int year, int month,
		Dictionary<(Guid Calendar, Guid Policy, int Year, int Month), PayrollMonth> cache, RegisterHolidays? register = null)
	{
		HrResolvedPolicies resolved;
		try
		{
			var monthEnd = PayrollRunRules.GetPayrollPolicyResolutionDate(year, month);
			resolved = register == null
				? await Policies.ResolveAsync(employeeId, monthEnd, includeSteps: false)
				: await Policies.ResolveHolidayAsync(register.Attendance, employeeId, monthEnd);
		}
		catch (Exception exception) when (exception is BusinessException or EntityNotFoundException)
		{
			return null;
		}

		var calendar = resolved.PayrollWorkCalendarPolicy;
		var key = (calendar.Id, resolved.PayrollPolicy.Id, year, month);
		if (cache.TryGetValue(key, out var cached)) return cached;
		var included = register == null
			? await Calendars.GetIncludedAsync(calendar.Id, year, month)
			: Calendars.IncludedInMonth(await register.RowsAsync(calendar), year, month);
		var overrides = resolved.PayrollPolicy.GetHolidayOverrides();
		var units = PayrollMonthCalendar.BuildWorkingUnitsByDate(year, month, included,
			resolved.PayrollPolicy.SaturdayWorkPolicy, overrides, calendar);
		var names = PayrollMonthCalendar.GetResolvedHolidayDaysInMonth(year, month, included, overrides)
			.GroupBy(day => day.Date).ToDictionary(group => group.Key, group => group.First().HolidayName);
		return cache[key] = new(units, names);
	}
}
