using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class EfCoreAttendanceSummaryCalendarReader
{
	private sealed record AssignedCalendar(bool Valid, bool WholePeriod, bool Linked, Guid? Calendar,
		AttendanceCaptureMode? Mode, Guid? PayrollCalendar, string? HolidayOverrides);

	private static IQueryable<AssignedCalendar> AssignedCalendars(ShikshaMitraDbContext db,
		IQueryable<HrPolicyAssignment> assignments, Guid year, DateTime first, DateTime through)
	{
		// Include partial assignments through payroll month end. Keep missing references
		// visible and check the same leave eligibility as HrPolicyResolver without loading rules.
		var pairs = assignments.Where(a => a.AcademicYearId == year).Select(a => new
		{
			a.AttendancePolicyId, a.PayrollPolicyId, a.LeavePolicyId,
			WholePeriod = a.EffectiveFrom <= first && (a.EffectiveTo == null || a.EffectiveTo >= through)
		}).Distinct();
		return
			from pair in pairs
			join attendance in db.Set<AttendancePolicy>() on pair.AttendancePolicyId equals attendance.Id into attendanceRows
			from attendance in attendanceRows.DefaultIfEmpty()
			join payroll in db.Set<PayrollPolicy>() on pair.PayrollPolicyId equals payroll.Id into payrollRows
			from payroll in payrollRows.DefaultIfEmpty()
			join calendar in db.Set<WorkCalendarPolicy>() on attendance.WorkCalendarPolicyId equals calendar.Id into calendarRows
			from calendar in calendarRows.DefaultIfEmpty()
			select new AssignedCalendar(
				(pair.LeavePolicyId == null || db.Set<LeavePolicy>().Any(leave =>
					leave.Id == pair.LeavePolicyId && leave.AcademicYearId == year && leave.IsActive && leave.Status == HrPolicyStatus.Active)) &&
					attendance != null && attendance.AcademicYearId == year &&
					attendance.Status == HrPolicyStatus.Active &&
					calendar != null && calendar.AcademicYearId == year && calendar.Status == HrPolicyStatus.Active &&
					payroll != null && payroll.AcademicYearId == year && payroll.Status == HrPolicyStatus.Active,
				pair.WholePeriod,
				calendar != null && calendar.HolidaySyncMode == WorkCalendarHolidaySyncMode.LinkedWithOverrides,
				(Guid?)attendance.WorkCalendarPolicyId,
				(AttendanceCaptureMode?)attendance.CaptureMode,
				(Guid?)payroll.WorkCalendarPolicyId, payroll.HolidayOverridesJson);
	}

	private async Task<bool> AddAssignedCalendarsAsync(ShikshaMitraDbContext db, IQueryable<HrPolicyAssignment> assignments,
		Guid year, DateTime first, DateTime through, Dictionary<Guid, bool> calendars, HashSet<AttendanceCaptureMode> modes)
	{
		var policies = AssignedCalendars(db, assignments, year, first, through);
		var additionalChecks = false;
		try
		{
			foreach (var item in await policies.ToListAsync(cancellation.Token))
			{
				if (!item.Valid || item.PayrollCalendar is not { } payrollCalendar || item.Calendar is not { } calendar || item.Mode is not { } mode) return false;
				if (PayrollPolicy.ReadHolidayOverrides(item.HolidayOverrides).Any(x => x == null || x.Date.Date >= first && x.Date.Date <= through)) return false;
				modes.Add(mode);
				calendars[calendar] = item.Linked;
				calendars.TryAdd(payrollCalendar, false);
				additionalChecks |= !item.WholePeriod || calendar != payrollCalendar;
			}

			// Keep the original single lookup for full-period, uniform assignments.
			if (!additionalChecks && modes.Count == 1) return true;

			var references = calendars.Keys.ToArray();
			var rows = await db.Set<WorkCalendarPolicy>().Where(x => x.AcademicYearId == year &&
				x.Status == HrPolicyStatus.Active && Enumerable.Contains(references, x.Id))
				.Select(x => new { x.Id, x.CustomWeeklyOffsJson, x.HolidaySyncMode })
				.ToListAsync(cancellation.Token);
			if (rows.Count != references.Length) return false;
			foreach (var row in rows)
			{
				_ = WorkCalendarPolicy.ReadCustomWeeklyOffs(row.CustomWeeklyOffsJson);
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
}
