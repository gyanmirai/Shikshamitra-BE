using System;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal static class SeededAttendanceCalendar
{
	// In the June to May demo calendars, early October has no seeded holiday.
	// Use a past Wednesday so correction tests also work on weekends and during vacation.
	internal static DateOnly WorkingDay
	{
		get
		{
			var today = EmployeeTestHelper.SchoolToday;
			var october = new DateOnly(today.Month > 10 ? today.Year : today.Year - 1, 10, 1);
			var offset = ((int)DayOfWeek.Wednesday - (int)october.DayOfWeek + 7) % 7;
			return october.AddDays(offset);
		}
	}
}
