using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class EfCoreAttendanceSummaryCalendarReader(
	IDbContextProvider<ShikshaMitraDbContext> contexts,
	ICancellationTokenProvider cancellation) : IAttendanceSummaryCalendarReader, ITransientDependency, IUnitOfWorkEnabled
{
	public async Task<AttendanceSummaryCalendar?> TryReadSharedAsync(DateOnly start, DateOnly end)
	{
		var db = await contexts.GetDbContextAsync();
		var first = start.ToDateTime(TimeOnly.MinValue);
		var through = PayrollRunRules.GetPayrollPolicyResolutionDate(end.Year, end.Month);
		var assignments = Assignments(db, first, through);
		var rows = await Defaults(db, assignments, first, through).ToListAsync(cancellation.Token);
		if (rows is not [{ Shared: true } policy]) return null;

		var calendars = new Dictionary<Guid, bool> { [policy.Calendar] = policy.Linked };
		var modes = new HashSet<AttendanceCaptureMode> { policy.CaptureMode };
		if (policy.Assigned && !await AddAssignedCalendarsAsync(db, assignments.Where(x => x.AcademicYearId == policy.Year),
			policy.Year, first, through, calendars, modes)) return null;

		// If every possible winner names the same holidays and payroll has no overrides,
		// weekly schedules cannot add or remove a holiday. Capture may still vary by day.
		var names = await ReadHolidaysAsync(db, policy.Year, calendars, start, end);
		return names == null ? null : new(modes.Count == 1 ? policy.CaptureMode : null, names);
	}

	public static async Task PreparePlansAsync(ShikshaMitraDbContext db, DateOnly start, DateOnly end,
		Guid year, Guid[] calendars, CancellationToken token)
	{
		var first = start.ToDateTime(TimeOnly.MinValue);
		var through = PayrollRunRules.GetPayrollPolicyResolutionDate(end.Year, end.Month);
		await AttendanceSummaryRead.PrepareAsync(Defaults(db, Assignments(db, first, through), first, through), token);
		await AttendanceSummaryRead.PrepareAsync(Holidays(db, year, calendars, [], start, end), token);
	}

	private static IQueryable<HrPolicyAssignment> Assignments(ShikshaMitraDbContext db, DateTime first, DateTime through) =>
		db.Set<HrPolicyAssignment>().Where(x => x.IsActive && x.EffectiveFrom <= through &&
			(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= first));

	private sealed record CalendarDefault(Guid Year, Guid Calendar, AttendanceCaptureMode CaptureMode,
		bool Assigned, bool Shared, bool Linked);

	private static IQueryable<CalendarDefault> Defaults(ShikshaMitraDbContext db,
		IQueryable<HrPolicyAssignment> assignments, DateTime first, DateTime through)
	{
		var years = db.Set<AcademicYear>().Where(y => y.StartDate <= through && y.EndDate >= first);
		// Start with a single covering school year and one usable set of defaults.
		// Check the references after Take(2) so an invalid calendar cannot hide a second default.
		var defaults =
			from year in years
			where year.StartDate <= first && year.EndDate >= through && !years.Any(other => other.Id != year.Id)
			join attendance in db.Set<AttendancePolicy>() on year.Id equals attendance.AcademicYearId
			join payroll in db.Set<PayrollPolicy>() on year.Id equals payroll.AcademicYearId
			join leave in db.Set<LeavePolicy>() on year.Id equals leave.AcademicYearId
			join calendar in db.Set<WorkCalendarPolicy>() on attendance.WorkCalendarPolicyId equals calendar.Id into defaultCalendars
			from calendar in defaultCalendars.DefaultIfEmpty()
			where attendance.IsDefault && attendance.Status == HrPolicyStatus.Active
				&& payroll.IsDefault && payroll.Status == HrPolicyStatus.Active
				&& leave.IsDefault && leave.IsActive && leave.Status == HrPolicyStatus.Active
			select new CalendarDefault(
				year.Id, attendance.WorkCalendarPolicyId, attendance.CaptureMode,
				assignments.Any(x => x.AcademicYearId == year.Id),
				calendar != null && calendar.Status == HrPolicyStatus.Active && calendar.AcademicYearId == year.Id &&
					payroll.WorkCalendarPolicyId == attendance.WorkCalendarPolicyId && payroll.HolidayOverridesJson == null,
				calendar != null && calendar.HolidaySyncMode == WorkCalendarHolidaySyncMode.LinkedWithOverrides);
		return defaults.Take(2);
	}

	private async Task<bool> AddAssignedCalendarsAsync(ShikshaMitraDbContext db, IQueryable<HrPolicyAssignment> assignments,
		Guid year, DateTime first, DateTime through, Dictionary<Guid, bool> calendars, HashSet<AttendanceCaptureMode> modes)
	{
		// Include partial assignments through payroll month end. Keep missing references
		// visible and check the same leave eligibility as HrPolicyResolver without loading rules.
		var pairs = assignments.Select(a => new
		{
			a.AttendancePolicyId, a.PayrollPolicyId, a.LeavePolicyId,
			WholePeriod = a.EffectiveFrom <= first && (a.EffectiveTo == null || a.EffectiveTo >= through)
		}).Distinct();
		var policies =
			from pair in pairs
			join attendance in db.Set<AttendancePolicy>() on pair.AttendancePolicyId equals attendance.Id into attendanceRows
			from attendance in attendanceRows.DefaultIfEmpty()
			join payroll in db.Set<PayrollPolicy>().AsNoTracking() on pair.PayrollPolicyId equals payroll.Id into payrollRows
			from payroll in payrollRows.DefaultIfEmpty()
			join calendar in db.Set<WorkCalendarPolicy>() on attendance.WorkCalendarPolicyId equals calendar.Id into calendarRows
			from calendar in calendarRows.DefaultIfEmpty()
			select new
			{
				Valid = (pair.LeavePolicyId == null || db.Set<LeavePolicy>().Any(leave =>
					leave.Id == pair.LeavePolicyId && leave.AcademicYearId == year && leave.IsActive && leave.Status == HrPolicyStatus.Active)) &&
					attendance != null && attendance.AcademicYearId == year &&
					attendance.Status == HrPolicyStatus.Active &&
					calendar != null && calendar.AcademicYearId == year && calendar.Status == HrPolicyStatus.Active &&
					payroll != null && payroll.AcademicYearId == year && payroll.Status == HrPolicyStatus.Active,
				pair.WholePeriod,
				Linked = calendar != null && calendar.HolidaySyncMode == WorkCalendarHolidaySyncMode.LinkedWithOverrides,
				Calendar = (Guid?)attendance.WorkCalendarPolicyId,
				Mode = (AttendanceCaptureMode?)attendance.CaptureMode,
				Payroll = payroll
			};
		var additionalChecks = false;
		try
		{
			foreach (var item in await policies.ToListAsync(cancellation.Token))
			{
				if (!item.Valid || item.Calendar is not { } calendar || item.Mode is not { } mode) return false;
				if (item.Payroll.GetHolidayOverrides().Any(x => x == null || x.Date.Date >= first && x.Date.Date <= through)) return false;
				modes.Add(mode);
				calendars[calendar] = item.Linked;
				calendars.TryAdd(item.Payroll.WorkCalendarPolicyId, false);
				additionalChecks |= !item.WholePeriod || calendar != item.Payroll.WorkCalendarPolicyId;
			}

			// Keep the original single lookup for full-period, uniform assignments.
			if (!additionalChecks && modes.Count == 1) return true;

			var references = calendars.Keys.ToArray();
			var rows = await db.Set<WorkCalendarPolicy>().AsNoTracking().Where(x => x.AcademicYearId == year &&
				x.Status == HrPolicyStatus.Active && Enumerable.Contains(references, x.Id)).ToListAsync(cancellation.Token);
			if (rows.Count != references.Length) return false;
			foreach (var row in rows)
			{
				_ = row.GetCustomWeeklyOffs();
				calendars[row.Id] = row.HolidaySyncMode == WorkCalendarHolidaySyncMode.LinkedWithOverrides;
			}
		}
		catch (JsonException)
		{
			// Let the individual resolver decide whether the unreadable policy applies.
			return false;
		}
		return true;
	}

	private sealed class HolidayRow
	{
		public required Guid Calendar { get; init; }
		public required DateOnly From { get; init; }
		public required DateOnly To { get; init; }
		public required string Name { get; init; }
	}

	private static IQueryable<HolidayRow> Holidays(ShikshaMitraDbContext db, Guid year, Guid[] ids,
		Guid[] linked, DateOnly start, DateOnly end)
	{
		var overrides = db.Set<WorkCalendarHoliday>().Where(x => x.AcademicYearId == year);
		var included = overrides.Where(x => Enumerable.Contains(ids, x.WorkCalendarPolicyId) && x.IsIncluded && x.FromDate <= end && x.ToDate >= start)
			.Select(x => new HolidayRow { Calendar = x.WorkCalendarPolicyId, From = x.FromDate, To = x.ToDate, Name = x.HolidayName });
		if (linked.Length != 0)
		{
			// Moved and excluded overrides suppress the original dates even outside this window.
			var central =
				from calendar in db.Set<WorkCalendarPolicy>().Where(x => x.AcademicYearId == year && Enumerable.Contains(linked, x.Id))
				join holiday in db.Set<Holiday>() on calendar.AcademicYearId equals holiday.AcademicYearId
				where holiday.StartDate <= end && holiday.EndDate >= start &&
					!overrides.Any(row => row.WorkCalendarPolicyId == calendar.Id && row.CalendarHolidayId == holiday.Id)
				select new HolidayRow { Calendar = calendar.Id, From = holiday.StartDate, To = holiday.EndDate, Name = holiday.HolidayName };
			included = included.Concat(central);
		}
		return included;
	}

	private async Task<Dictionary<DateOnly, string>?> ReadHolidaysAsync(ShikshaMitraDbContext db, Guid year,
		Dictionary<Guid, bool> calendars, DateOnly start, DateOnly end)
	{
		var ids = calendars.Keys.ToArray();
		var linked = calendars.Where(x => x.Value).Select(x => x.Key).ToArray();
		var included = Holidays(db, year, ids, linked, start, end);
		var byCalendar = (await included.ToListAsync(cancellation.Token)).ToLookup(x => x.Calendar);
		Dictionary<DateOnly, string>? common = null;
		foreach (var id in ids)
		{
			var names = StaffHolidayReader.NamesByDate(byCalendar[id].OrderBy(x => x.From).ThenBy(x => x.Name)
				.Select(x => new StaffHolidayReader.HolidayRange(x.From, x.To, x.Name)), start, end);
			common ??= names;
			if (names.Count != common.Count || names.Any(pair => common.GetValueOrDefault(pair.Key) != pair.Value))
				return null;
		}
		return common;
	}
}
