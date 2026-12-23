using System;
using System.Globalization;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Calendar;

[TestModule(TestTraits.Modules.HR)]
public class MeetingRecurrence_Tests
{
	private static readonly DateOnly First = new(2026, 12, 23);

	[Theory]
	[InlineData("""{"repeatFrequency":"Daily"}""", "2027-01-01", "2026-12-22")]
	[InlineData("""{"repeatFrequency":"Weekly"}""", "2027-01-06", "2027-01-05")]
	[InlineData("""{"repeatFrequency":"Weekly","customDays":[]}""", "2027-01-13", "2027-01-12")]
	[InlineData("""{"repeatFrequency":"Monthly"}""", "2027-01-23", "2027-01-22")]
	[InlineData("""{"repeatFrequency":"Weekly","customDays":["Monday","Thursday"]}""", "2027-01-04", "2027-01-06")]
	[InlineData("""{"repeatFrequency":"Monthly","monthlyOption":"onDay","onDay":"31"}""", "2027-01-31", "2027-02-28")]
	[InlineData("""{"repeatFrequency":"Monthly","monthlyOption":"onThe","onTheWeek":"Last","onTheDay":"Friday"}""", "2027-01-29", "2027-01-22")]
	[InlineData("""{"repeatFrequency":"Custom","customInterval":"days","customIntervalCount":"3"}""", "2027-01-01", "2027-01-02")]
	[InlineData("""{"repeatFrequency":"Custom","customInterval":"weeks","customIntervalCount":2,"customDays":["Wednesday"]}""", "2027-01-06", "2027-01-13")]
	[InlineData("""{"repeatFrequency":"Custom","customInterval":"months","customIntervalCount":2,"monthlyOption":"onThe","onTheWeek":"Second","onTheDay":"Tuesday"}""", "2027-02-09", "2027-01-12")]
	[TestTier(TestTraits.Tiers.Important)]
	public void Should_Resolve_Only_Selected_Calendar_Days(string fields, string included, string excluded)
	{
		var json = fields[..^1] + ""","repeatUntil":"2027-02-28"}""";
		var schedule = MeetingRecurrence.Parse(json, First).ShouldNotBeNull();
		schedule.Includes(First).ShouldBeTrue();
		schedule.Includes(DateOnly.Parse(included, CultureInfo.InvariantCulture)).ShouldBeTrue();
		schedule.Includes(DateOnly.Parse(excluded, CultureInfo.InvariantCulture)).ShouldBeFalse();
		schedule.Includes(new DateOnly(2027, 3, 1)).ShouldBeFalse();
	}

	[Theory]
	[InlineData("""{"repeatFrequency":"Custom","customInterval":"days","customIntervalCount":7}""")]
	[InlineData("""{"repeatFrequency":"Custom","customInterval":"weeks","customIntervalCount":3,"customDays":["Sunday","Wednesday"]}""")]
	[InlineData("""{"repeatFrequency":"Monthly","monthlyOption":"onDay","onDay":31}""")]
	[InlineData("""{"repeatFrequency":"Custom","customInterval":"months","customIntervalCount":2,"monthlyOption":"onThe","onTheWeek":"Last","onTheDay":"Friday"}""")]
	[TestTier(TestTraits.Tiers.Important)]
	public void Series_filters_agree_with_visible_dates(string fields)
	{
		var json = fields[..^1] + ""","repeatUntil":"2027-05-31"}""";
		var schedule = MeetingRecurrence.Parse(json, First).ShouldNotBeNull();
		for (int offset = -10; offset <= 170; offset++)
		{
			var day = First.AddDays(offset);
			var expected = false;
			for (int i = 0; i < 5; i++) expected |= schedule.Includes(day.AddDays(i));
			schedule.Overlaps(day, day.AddDays(4)).ShouldBe(expected);
		}
	}

	[Theory]
	[InlineData(null)]
	[InlineData("bad json")]
	[InlineData("""{"repeatFrequency":"Daily","repeatUntil":"2026-12-22"}""")]
	[InlineData("""{"repeatFrequency":"Weekly","customDays":["1"],"repeatUntil":"2027-03-01"}""")]
	[InlineData("""{"repeatFrequency":"Custom","customInterval":"days","customIntervalCount":0,"repeatUntil":"2027-03-01"}""")]
	[InlineData("""{"repeatFrequency":"Monthly","monthlyOption":"onDay","onDay":32,"repeatUntil":"2027-03-01"}""")]
	[TestTier(TestTraits.Tiers.Important)]
	public void Should_Not_Guess_Occurrences_For_Invalid_Schedules(string? json)
		=> MeetingRecurrence.Parse(json, First).ShouldBeNull();
}
