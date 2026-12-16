using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Employees;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public static class SeededAttendanceCalendar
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

	// The earliest seeded year starts last June. Until May 10 has passed,
	// the previous May is outside the seed window, so use last December's break.
	internal static (DateOnly Date, string Name) LongHoliday(DateOnly today)
	{
		var summer = new DateOnly(today.Year, 5, 10);
		return summer < today ? (summer, "Summer Vacation") : (new DateOnly(today.Year - 1, 12, 13), "Diwali Break");
	}

	public static IEnumerable<object[]> Holidays() =>
		HolidayCases(EmployeeTestHelper.SchoolToday).Select(x => new object[] { x.Date.ToDateTime(TimeOnly.MinValue), x.Name });

	internal static IEnumerable<(DateOnly Date, string Name)> HolidayCases(DateOnly today)
	{
		var year = today > new DateOnly(today.Year, 12, 15) ? today.Year : today.Year - 1;
		// Match the demo seeder. If the break misses a weekend day, use a single-day school holiday.
		var dates = new List<(DateOnly Date, string Name)> { LongHoliday(today) };
		for (var day = 15; day >= 11; day--) dates.Add((new DateOnly(year, 12, day), "Diwali Break"));
		dates.Add((new DateOnly(year, 7, 15), "Founders Day"));
		dates.Add((new DateOnly(year, 8, 15), "Independence Day"));
		dates.Add((new DateOnly(year, 11, 5), "Annual Function Workday"));
		yield return dates.First(x => x.Date.DayOfWeek == DayOfWeek.Saturday);
		yield return dates.First(x => x.Date.DayOfWeek == DayOfWeek.Sunday);
		yield return dates.First(x => x.Date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));
	}
}

public class SeededAttendanceCalendar_Tests
{
	[Fact]
	public void Holiday_Cases_Should_Remain_Distinct_Seeded_And_In_The_Past_Across_Calendar_Rollovers()
	{
		foreach (var year in Enumerable.Range(2026, 28))
		foreach (var (month, day) in new[] { (1, 1), (5, 10), (5, 11), (12, 15), (12, 16) })
		{
			var today = new DateOnly(year, month, day);
			var dates = SeededAttendanceCalendar.HolidayCases(today).Select(x => x.Date).ToList();
			Assert.Equal(3, dates.Distinct().Count());
			Assert.Contains(dates, x => x.DayOfWeek == DayOfWeek.Saturday);
			Assert.Contains(dates, x => x.DayOfWeek == DayOfWeek.Sunday);
			Assert.Contains(dates, x => x.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));
			Assert.All(dates, date => Assert.InRange(date, new DateOnly(year - 1, 6, 2), today.AddDays(-1)));
		}
	}
}
