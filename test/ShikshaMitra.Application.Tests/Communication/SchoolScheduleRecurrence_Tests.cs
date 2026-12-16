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

	private static SchoolScheduleInput Schedule(DateTime start, SchoolScheduleRepeat repeat) => new()
	{
		StartLocal = start, EndLocal = start.AddMinutes(30), Repeat = repeat, TimeZone = "Asia/Kolkata"
	};
}
