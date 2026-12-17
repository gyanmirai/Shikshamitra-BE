using System;
using System.Linq;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Communication;

public class SchoolScheduleRecurrence_Tests
{
	[Fact]
	public void Every_other_week_counts_each_selected_weekday()
	{
		var form = Schedule(new DateTime(2027, 1, 4, 10, 0, 0), new SchoolScheduleRepeat
		{ Frequency = "Weekly", Days = [1, 3], Interval = 2, EndMode = "After", Count = 6 });
		var dates = SchoolScheduleRecurrence.Expand(form, SchoolScheduleRecurrence.Validate(form), new DateTime(2027, 3, 1)).ToArray();
		Assert.Equal(new[] { "2027-01-04", "2027-01-06", "2027-01-18", "2027-01-20", "2027-02-01", "2027-02-03" }, dates.Select(date => date.Key));
		Assert.All(dates, date => Assert.Equal(TimeSpan.FromMinutes(30), date.End - date.Start));
	}

	[Fact]
	public void Monthly_fixed_date_skips_short_months_and_explicit_last_day_includes_them()
	{
		var until = new DateTime(2027, 3, 31);
		var pattern = new SchoolScheduleRepeat { Frequency = "Monthly", EndMode = "OnDate", Until = until };
		var form = Schedule(new DateTime(2027, 1, 31, 9, 0, 0), pattern);
		var zone = SchoolScheduleRecurrence.Validate(form);
		Assert.Equal(new[] { "2027-01-31", "2027-03-31" }, SchoolScheduleRecurrence.Expand(form, zone, until).Select(item => item.Key));
		pattern.MonthPattern = "LastDay";
		Assert.Equal(new[] { "2027-01-31", "2027-02-28", "2027-03-31" }, SchoolScheduleRecurrence.Expand(form, zone, until).Select(item => item.Key));
	}

	[Fact]
	public void Weekly_preserves_local_time_when_the_offset_changes()
	{
		var form = Schedule(new DateTime(2027, 3, 1, 10, 0, 0), new SchoolScheduleRepeat
		{ Frequency = "Weekly", Days = [1], EndMode = "After", Count = 4 });
		form.TimeZone = "America/New_York";
		var dates = SchoolScheduleRecurrence.Expand(form, SchoolScheduleRecurrence.Validate(form), new DateTime(2027, 4, 1)).ToArray();
		Assert.All(dates, date => Assert.Equal(10, date.Start.Hour));
		Assert.NotEqual(dates[0].Start.Offset, dates[^1].Start.Offset);
	}

	[Fact]
	public void Weekly_rejects_mismatched_start_and_all_day_supports_one_date()
	{
		var start = new DateTime(2027, 1, 4);
		var form = Schedule(start, new SchoolScheduleRepeat { Frequency = "Weekly", Days = [2], EndMode = "Never" });
		Assert.Throws<UserFriendlyException>(() => SchoolScheduleRecurrence.Validate(form));
		form.Repeat = null;
		form.AllDay = true;
		form.EndLocal = form.StartLocal;
		var date = Assert.Single(SchoolScheduleRecurrence.Expand(form, SchoolScheduleRecurrence.Validate(form), start));
		Assert.Equal(TimeSpan.FromDays(1), date.End - date.Start);
	}

	[Fact]
	public void Academic_year_rejects_out_of_range_dates_and_occurrence_counts()
	{
		var yearStart = new DateTime(2026, 4, 1);
		var yearEnd = new DateTime(2027, 3, 31);
		var form = Schedule(new DateTime(2027, 2, 15, 10, 0, 0), new SchoolScheduleRepeat
		{ Frequency = "Monthly", EndMode = "After", Count = 3 });
		Assert.Throws<UserFriendlyException>(() => SchoolScheduleRecurrence.MakeAcademicYearDates(form, yearStart, yearEnd));
		form.Repeat!.EndMode = "OnDate";
		form.Repeat.Until = yearEnd.AddDays(1);
		Assert.Throws<UserFriendlyException>(() => SchoolScheduleRecurrence.MakeAcademicYearDates(form, yearStart, yearEnd));
		form.Repeat = null;
		form.StartLocal = yearStart.AddDays(-1);
		Assert.Throws<UserFriendlyException>(() => SchoolScheduleRecurrence.ValidateAcademicYearDates(form, yearStart, yearEnd));
		form.StartLocal = yearEnd;
		form.EndLocal = yearEnd.AddDays(1);
		Assert.Throws<UserFriendlyException>(() => SchoolScheduleRecurrence.ValidateAcademicYearDates(form, yearStart, yearEnd));
	}

	[Fact]
	public void Academic_year_end_rule_preserves_the_last_complete_occurrence()
	{
		var yearStart = new DateTime(2026, 4, 1);
		var yearEnd = new DateTime(2027, 3, 31);
		var repeat = new SchoolScheduleRepeat { Frequency = "Daily", EndMode = "Never" };
		var form = Schedule(yearEnd.AddDays(-2).AddHours(22), repeat);
		form.EndLocal = form.StartLocal!.Value.AddHours(4);
		var dates = SchoolScheduleRecurrence.MakeAcademicYearDates(form, yearStart, yearEnd);
		Assert.Equal(new[] { "2027-03-29", "2027-03-30" }, dates.Select(item => item.Key));
		Assert.Equal("AcademicYear", repeat.EndMode);
		Assert.Equal(dates, SchoolScheduleRecurrence.Expand(form, SchoolScheduleRecurrence.Validate(form), yearEnd.AddYears(1)));
		Assert.Equal(yearEnd.AddDays(-1), repeat.Until);
	}

	[Fact]
	public void All_day_event_can_use_the_last_day_of_the_academic_year()
	{
		var yearEnd = new DateTime(2027, 3, 31);
		var form = Schedule(yearEnd, new SchoolScheduleRepeat { Frequency = "Daily", EndMode = "Never" });
		form.AllDay = true;
		form.EndLocal = yearEnd;
		var date = Assert.Single(SchoolScheduleRecurrence.MakeAcademicYearDates(form, yearEnd.AddMonths(-11), yearEnd));
		Assert.Equal(TimeSpan.FromDays(1), date.End - date.Start);
	}

	[Fact]
	public void New_meetings_use_one_day_and_new_events_do_not_repeat()
	{
		var start = new DateTime(2027, 1, 4, 10, 0, 0);
		var form = Schedule(start, new SchoolScheduleRepeat { Frequency = "Daily" });
		form.Kind = "Meeting";
		SchoolScheduleRecurrence.ValidateTimingShape(form, null);
		form.EndLocal = start.AddDays(1);
		Assert.Throws<UserFriendlyException>(() => SchoolScheduleRecurrence.ValidateTimingShape(form, null));
		form.Kind = "Event";
		Assert.Throws<UserFriendlyException>(() => SchoolScheduleRecurrence.ValidateTimingShape(form, null));
		form.Repeat = null;
		SchoolScheduleRecurrence.ValidateTimingShape(form, null);
	}

	[Fact]
	public void Draft_timing_rejects_passed_school_local_times()
	{
		var start = new DateTime(2027, 1, 4, 10, 0, 0);
		var form = Schedule(start, new SchoolScheduleRepeat { Frequency = "Daily" });
		var now = new DateTimeOffset(start, TimeSpan.FromMinutes(330));
		Assert.Throws<UserFriendlyException>(() => SchoolScheduleRecurrence.ValidateFutureTimes(form, now));
		SchoolScheduleRecurrence.ValidateFutureTimes(form, now.AddMinutes(-1));
		form.StartLocal = null;
		form.EndLocal = null;
		form.Repeat = new SchoolScheduleRepeat { Frequency = "Daily", EndMode = "OnDate", Until = start.Date.AddDays(-1) };
		Assert.Throws<UserFriendlyException>(() => SchoolScheduleRecurrence.ValidateFutureTimes(form, now));
	}

	private static SchoolScheduleInput Schedule(DateTime start, SchoolScheduleRepeat repeat) => new()
	{
		StartLocal = start, EndLocal = start.AddMinutes(30), Repeat = repeat, TimeZone = "Asia/Kolkata"
	};
}
