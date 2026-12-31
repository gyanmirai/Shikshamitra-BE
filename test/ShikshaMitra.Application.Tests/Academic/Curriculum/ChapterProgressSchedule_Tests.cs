using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.ClassManagement.ChapterProgress;

public class ChapterProgressSchedule_Tests
{
    [Fact]
    public void Working_days_match_inclusive_weekdays_for_every_start_day_and_remainder()
    {
        var monday = new DateTime(2026, 1, 5);
        for (var offset = 0; offset < 7; offset++)
        {
            var start = monday.AddDays(offset);
            for (var days = 0; days <= 35; days++)
            {
                var expected = Enumerable.Range(0, days + 1)
                    .Count(i => start.AddDays(i).DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday);
                ChapterProgressSchedule.CountWorkingDays(start, start.AddDays(days)).ShouldBe(expected);
            }
        }
        ChapterProgressSchedule.CountWorkingDays(monday, monday.AddDays(-1)).ShouldBe(0);
        ChapterProgressSchedule.CountWorkingDays(DateTime.MaxValue.Date, DateTime.MaxValue.Date).ShouldBe(1);
    }

    [Theory]
    [InlineData(100, 100, true, "Completed")]
    [InlineData(50, 50, false, "On Track")]
    [InlineData(40, 50, false, "Slightly Behind")]
    [InlineData(25, 50, false, "Delayed")]
    [InlineData(24, 50, false, "Critically Delayed")]
    public void Status_preserves_delay_boundaries(int current, int expected, bool completed, string status)
    {
        ChapterProgressSchedule.CalculateScheduleStatus(current, expected, completed).ShouldBe(status);
    }
}
