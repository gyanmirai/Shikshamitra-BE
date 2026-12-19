using System;
using System.Linq;
using Xunit;

namespace ShikshaMitra.Communication;

public class SchoolScheduleCalendar_Tests
{
	[Fact]
	public void Calendar_expands_recurrence_and_retains_moved_occurrence_keys()
	{
		var state = Repeat();
		var moved = new SchoolScheduleSlot("2027-01-07", Utc(4, 14), Utc(4, 15));
		state.Exceptions[moved.Key] = new(false, moved);

		var dates = state.CalendarDates(Utc(4, 0), Utc(5, 0), includeCancelled: true).ToList();
		Assert.Contains(dates, item => item.Slot == moved && !item.Cancelled);
		Assert.Equal(moved, state.CalendarOccurrence(moved.Key)?.Slot);
		Assert.Equal(2, dates.Count);
	}

	[Fact]
	public void Calendar_marks_an_explicit_cancellation_without_losing_the_edited_slot()
	{
		var state = Repeat();
		var moved = new SchoolScheduleSlot("2027-01-05", Utc(8, 14), Utc(8, 15));
		state.Exceptions[moved.Key] = new(true, moved);

		var selected = state.CalendarOccurrence(moved.Key);
		Assert.NotNull(selected);
		Assert.Equal(moved, selected.Value.Slot);
		Assert.True(selected.Value.Cancelled);
		Assert.DoesNotContain(state.CalendarDates(Utc(4, 0), Utc(9, 0), includeCancelled: false), item => item.Slot.Key == moved.Key);
	}

	[Fact]
	public void Calendar_includes_a_multiday_event_that_started_before_the_window()
	{
		var state = Repeat();
		state.Form.Repeat = null;
		state.Form.AllDay = true;
		state.Form.EndLocal = Utc(6, 0).DateTime;
		var only = Assert.Single(state.CalendarDates(Utc(6, 0), Utc(7, 0), includeCancelled: true));
		Assert.Equal("2027-01-04", only.Slot.Key);
		Assert.Empty(state.CalendarDates(Utc(7, 0), Utc(8, 0), includeCancelled: true));
	}

	[Fact]
	public void Range_expansion_preserves_weekly_intervals_and_repeat_count()
	{
		var state = Repeat();
		state.Form.Repeat = new()
		{
			Frequency = "Weekly", Days = [1, 3], Interval = 2, EndMode = "OnDate", Until = new DateTime(2027, 2, 1)
		};
		var dates = state.CalendarDates(Utc(17, 0), Utc(24, 0), includeCancelled: true).ToArray();
		Assert.Equal(new[] { "2027-01-18", "2027-01-20" }, dates.Select(item => item.Slot.Key));
		state.Form.Repeat.EndMode = "After";
		state.Form.Repeat.Count = 3;
		Assert.Equal("2027-01-18", Assert.Single(state.CalendarDates(Utc(17, 0), Utc(24, 0), includeCancelled: true)).Slot.Key);
	}

	[Fact]
	public void Calendar_distinguishes_cancelled_following_slots_from_a_replaced_series()
	{
		var state = Repeat();
		state.Cutoff = new DateTime(2027, 1, 5);
		Assert.Single(state.CalendarDates(Utc(4, 0), Utc(9, 0), includeCancelled: true));
		Assert.Null(state.CalendarOccurrence("2027-01-05"));

		state.CancelledFrom = state.Cutoff;
		state.CancelledBefore = new DateTime(2027, 1, 7);
		var dates = state.CalendarDates(Utc(4, 0), Utc(9, 0), includeCancelled: true).ToArray();
		Assert.Equal(new[] { "2027-01-04", "2027-01-05", "2027-01-06" }, dates.Select(item => item.Slot.Key));
		Assert.Equal(new[] { false, true, true }, dates.Select(item => item.Cancelled));
		Assert.Null(state.CalendarOccurrence("2027-01-07"));
	}

	[Fact]
	public void Legacy_terminal_occurrence_cancellation_does_not_cancel_historical_dates()
	{
		var state = Repeat();
		state.Cutoff = new DateTime(2027, 1, 6);
		state.Cancelled = true;
		state.Exceptions["2027-01-06"] = new(true);
		state.Exceptions["2027-01-07"] = new(true);

		var dates = state.CalendarDates(Utc(4, 0), Utc(9, 0), includeCancelled: true).ToList();
		Assert.Equal(new[] { false, false, true, true }, dates.Select(item => item.Cancelled));
		Assert.False(state.CalendarOccurrence("2027-01-04")!.Value.Cancelled);
	}

	private static DateTimeOffset Utc(int day, int hour) => new(2027, 1, day, hour, 0, 0, TimeSpan.Zero);

	private static SchoolScheduleState Repeat() => new()
	{
		Form = new SchoolScheduleInput
		{
			StartLocal = Utc(4, 10).DateTime, EndLocal = Utc(4, 11).DateTime, TimeZone = "UTC",
			Repeat = new SchoolScheduleRepeat { Frequency = "Daily", EndMode = "After", Count = 4 }
		}
	};
}
