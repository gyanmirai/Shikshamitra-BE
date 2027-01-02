using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Employees;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterLookupReader
{
	internal Task<Dictionary<(Guid EmployeeId, DateOnly Date), string>> BuildStaffHolidayLookupAsync(
		IEnumerable<(Guid EmployeeId, DateOnly Date)> staffDays) => staffHolidays.Value.ReadAsync(staffDays);

	private sealed record CalendarStaff(Guid Id, Guid RoleId, string? Department, EmployeeGroupType? EmployeeGroup,
		string? FirstName, string? LastName, GenderType? GenderType) : IEmployeeGroupCandidate
	{
		public string EmployeeName => string.Join(" ", new[] { FirstName, LastName }.Where(x => !string.IsNullOrWhiteSpace(x)));
	}

	private async Task<List<CalendarStaff>> ReadCalendarStaffAsync(Guid[] ids)
	{
		var query = await employeeRepository.Value.GetQueryableAsync();
		return await asyncExecuter.ToListAsync(query.Where(x => Enumerable.Contains(ids, x.Id))
			.Select(x => new CalendarStaff(x.Id, x.RoleId, x.Department, x.EmployeeGroup, x.FirstName, x.LastName, x.GenderType)));
	}

	// Reuse policy assignments and holiday intervals while building bounded windows of staff-days.
	internal sealed class ReportCalendar(IDisposable batch, Dictionary<(Guid EmployeeId, DateOnly Date), string> holidays) : IDisposable
	{
		internal Dictionary<Guid, IReadOnlyList<int>> WeeklyOffs { get; } = [];
		internal Dictionary<(Guid EmployeeId, DateOnly Date), string> Holidays { get; } = holidays;
		public void Dispose() => batch.Dispose();
	}

	internal async Task<ReportCalendar> OpenReportCalendarAsync(Guid[] ids, DateOnly start, DateOnly end)
	{
		var staff = await ReadCalendarStaffAsync(ids);
		var dates = Enumerable.Range(start.DayNumber, end.DayNumber - start.DayNumber + 1).Select(DateOnly.FromDayNumber).ToList();
		var holidays = await staffHolidays.Value.ReadBatchAsync(staff, dates);
		return new(await Calendars.BeginReadBatchAsync(staff, start, end), holidays);
	}

	internal async Task<Dictionary<(Guid EmployeeId, DateOnly Date), RegisterCalendarDay>> BuildEmployeeCalendarLookupAsync(
		IEnumerable<Guid> employeeIds,
		IEnumerable<DateOnly> dates,
		bool includeWeeklyOffs = false, bool holidaysOnly = false, ReportCalendar? report = null) =>
		(await BuildCalendarAsync(employeeIds, dates, includeWeeklyOffs, holidaysOnly, report, null)).Days;

	internal Task<(Dictionary<(Guid, DateOnly), RegisterCalendarDay> Days, AttendanceCaptureMode? SharedMode)>
		BuildRosterCalendarAsync(IReadOnlyList<IEmployeeGroupCandidate> roster, IEnumerable<DateOnly> dates,
			bool includeWeeklyOffs, bool summaryOnly, ReportCalendar? report, AttendanceSummaryCalendar? common = null,
			bool expansion = false) =>
		BuildCalendarAsync(roster.Select(person => person.Id), dates, includeWeeklyOffs, summaryOnly, report,
			summaryOnly || common != null ? roster : null, common, expansion);

	private async Task<(Dictionary<(Guid, DateOnly), RegisterCalendarDay> Days, AttendanceCaptureMode? SharedMode)>
		BuildCalendarAsync(IEnumerable<Guid> employeeIds, IEnumerable<DateOnly> dates, bool includeWeeklyOffs,
			bool holidaysOnly, ReportCalendar? report, IReadOnlyList<IEmployeeGroupCandidate>? roster,
			AttendanceSummaryCalendar? common = null, bool expansion = false)
	{
		var distinctEmployeeIds = employeeIds.Distinct().ToList();
		var dateList = dates.Distinct().OrderBy(x => x).ToList();
		if (distinctEmployeeIds.Count == 0 || dateList.Count == 0)
		{
			return ([], null);
		}

		var result = new Dictionary<(Guid EmployeeId, DateOnly Date), RegisterCalendarDay>();
		var start = dateList.First();
		var end = dateList.Last();
		var candidates = common == null && (report == null || !includeWeeklyOffs)
			? await staffHolidays.Value.ReadDatesAsync(start, end) : null;
		RegisterReadDiagnostics.Mark(RegisterPhase.Candidates);
		if (holidaysOnly && !includeWeeklyOffs && candidates != null)
		{
			dateList.RemoveAll(date => !candidates.Possible.Contains(date));
			if (dateList.Count == 0) return (result, null);
		}

		// Without any school holiday or included override, no payroll calendar can add
		// a holiday here. Still prove the employee's attendance rules through month end.
		var ordinary = expansion && report == null && !includeWeeklyOffs && candidates?.Possible.Count == 0;
		if ((common != null || ordinary) && distinctEmployeeIds is [var employee] &&
			await services.LazyGetRequiredService<IAttendanceRegisterPolicyReader>()
				.TryReadAsync(employee, start, end, sharedHolidays: common != null) is { } rules)
		{
			var year = rules.Default.Policy.AcademicYearId;
			var index = rules.Dated == null ? null : BuildAssignmentIndex(roster![0], year, rules.Dated);
			Dictionary<Guid, IReadOnlyList<int>> schedules = [];
			foreach (var date in dateList)
			{
				var rule = index?.Select(employee, year, date) is { } assignment
					? rules.Dated!.Rules[assignment.AttendancePolicyId] : rules.Default;
				if (!schedules.TryGetValue(rule.Calendar.Id, out var weeklyOffs))
					schedules.Add(rule.Calendar.Id, weeklyOffs = rule.Calendar.GetCustomWeeklyOffs());
				var weeklyOff = ShikshaMitra.HR.Payroll.Services.PayrollMonthCalendar.IsWeeklyOff(
					date.DayOfWeek, rule.Calendar.WeeklyOffPattern, weeklyOffs);
				var name = common?.Holidays.GetValueOrDefault(date);
				result.Add((employee, date), new(name == null ? null : new HolidayInfo(name), rule.Policy, weeklyOff, null));
			}
			return (result, rules.Dated == null ? rules.Default.Policy.CaptureMode : null);
		}

		var calendars = Calendars;
		var staff = report == null ? roster ?? await ReadCalendarStaffAsync([.. distinctEmployeeIds]) : null;
		// A holiday in a partial month still depends on the assignment in effect on its last day.
		var monthEnd = new DateOnly(end.Year, end.Month, DateTime.DaysInMonth(end.Year, end.Month));
		using var batch = staff == null ? null : await calendars.BeginReadBatchAsync(staff, start, monthEnd);
		var weeklyOffsByCalendar = report?.WeeklyOffs ?? [];
		// With no assignments the same attendance and month-end payroll rules cover every
		// authorized employee. Evaluate once, including school fallback and calendar validation.
		var shared = holidaysOnly && !includeWeeklyOffs && roster != null && staff != null &&
			await calendars.HasOnlyDefaultPoliciesAsync(start, monthEnd);
		IReadOnlyList<IEmployeeGroupCandidate>? selected = shared ? [staff![0]] : staff;
		var holidays = common == null
			? report?.Holidays ?? await staffHolidays.Value.ReadBatchAsync(selected!, dateList, calendars, candidates)
			: null;

		foreach (var employeeId in shared ? distinctEmployeeIds.Take(1) : distinctEmployeeIds)
		{
			(DateOnly Date, AttendancePolicy Policy, WorkCalendarPolicy Calendar)? previous = null;
			foreach (var date in dateList)
			{
				(AttendancePolicy Policy, WorkCalendarPolicy Calendar) resolved;
				try
				{
					if (previous is { } prior && calendars.CanReuseAttendanceCalendar(employeeId, prior.Date, date))
						resolved = (prior.Policy, prior.Calendar);
					else
					{
						resolved = await calendars.ResolveAttendanceAsync(employeeId, date.ToDateTime(TimeOnly.MinValue));
						previous = (date, resolved.Policy, resolved.Calendar);
					}
				}
				catch (Exception exception) when (exception is BusinessException or Volo.Abp.Domain.Entities.EntityNotFoundException)
				{
					if (includeWeeklyOffs) throw;
					previous = null;
					var issue = exception switch
					{
						BusinessException error when error.Code is HRErrorCodes.HrPolicyInvalidWorkCalendar or HRErrorCodes.WorkCalendarPolicyMustBeActive => "calendarUnavailable",
						Volo.Abp.Domain.Entities.EntityNotFoundException error when error.EntityType == typeof(WorkCalendarPolicy) => "calendarUnavailable",
						_ => "attendancePolicyUnavailable"
					};
					candidates ??= await staffHolidays.Value.ReadDatesAsync(start, end);
					var fallback = candidates.Published.TryGetValue(date, out var name) ? new HolidayInfo(name) : null;
					result.Add((employeeId, date), new(fallback, null, false, issue));
					continue;
				}

				var calendarId = resolved.Calendar.Id;
				if (!weeklyOffsByCalendar.TryGetValue(calendarId, out var customWeeklyOffs))
				{
					customWeeklyOffs = resolved.Calendar.GetCustomWeeklyOffs();
					weeklyOffsByCalendar.Add(calendarId, customWeeklyOffs);
				}
				var weeklyOff = ShikshaMitra.HR.Payroll.Services.PayrollMonthCalendar.IsWeeklyOff(
					date.DayOfWeek, resolved.Calendar.WeeklyOffPattern, customWeeklyOffs);
				var holidayName = common != null ? common.Holidays.GetValueOrDefault(date)
					: holidays!.GetValueOrDefault((employeeId, date));
				var dayHoliday = includeWeeklyOffs && weeklyOff ? new HolidayInfo("Weekly off")
					: holidayName != null ? new HolidayInfo(holidayName) : null;
				result.Add((employeeId, date), new(dayHoliday, resolved.Policy, weeklyOff, null));
			}
		}

		if (!shared) return (result, null);

		var firstId = distinctEmployeeIds[0];
		foreach (var employeeId in distinctEmployeeIds.Skip(1))
			foreach (var date in dateList)
				result.Add((employeeId, date), result[(firstId, date)]);
		// Missing or invalid policies still require the normal capture fallback.
		return (result, result[(firstId, dateList[0])].Policy?.CaptureMode);
	}

	private static AttendanceAssignmentIndex BuildAssignmentIndex(
		IEmployeeGroupCandidate person, Guid year, AttendanceRegisterAssignments dated)
	{
		var current = dated.Groups.Where(group => HrPolicyGroupMembership.MatchesEmployee(group, person))
			.Select(group => group.Id.ToString("D")).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var membership = new DatedPolicyMembership(current, dated.Changes);
		return new(dated.Assignments, [], new() { [(person.Id, year)] = membership });
	}
}
