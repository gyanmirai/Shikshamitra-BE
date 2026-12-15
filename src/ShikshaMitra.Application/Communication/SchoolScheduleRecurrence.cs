using System;
using System.Collections.Generic;
using Volo.Abp;

namespace ShikshaMitra.Communication;

internal static class SchoolScheduleRecurrence
{
	internal const int MaximumOccurrences = 400;
	internal static readonly TimeSpan BookingWindow = TimeSpan.FromDays(366);

	internal static TimeZoneInfo GetZone(string id)
	{
		if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)) return zone;
		throw Invalid("Select a valid time zone.");
	}

	internal static TimeZoneInfo Validate(SchoolScheduleInput form)
	{
		if (form.StartLocal is not { } start || form.EndLocal is not { } end ||
			start.Year is < 1900 or > 9900 || end.Year > 9900 ||
			(form.AllDay ? end.Date < start.Date : end <= start))
			throw Invalid("Select a valid start and end. The end must follow the start.");
		var zone = GetZone(form.TimeZone);
		var repeat = form.Repeat;
		if (repeat is null) return zone;
		if (repeat.Frequency is not ("Daily" or "Weekdays" or "Weekly" or "Monthly" or "Yearly") ||
			repeat.Interval is < 1 or > 99 || repeat.Days.Exists(day => day is < 0 or > 6))
			throw Invalid("Select a valid repeat pattern and interval.");
		if (repeat.Frequency == "Weekly" && repeat.Days.Count == 0)
			throw Invalid("Choose at least one weekday.");
		if (repeat.Frequency is "Monthly" or "Yearly" && (repeat.MonthPattern is not ("Date" or "LastDay" or "Weekday") ||
			(repeat.MonthPattern == "Weekday" && (repeat.Ordinal is not (-1 or 1 or 2 or 3 or 4) || repeat.Weekday is < 0 or > 6))))
			throw Invalid("Choose a valid day or weekday of the month.");
		if (repeat.EndMode is not ("OnDate" or "After" or "Never") ||
			(repeat.EndMode == "After" && (repeat.Count is null or < 1 or > MaximumOccurrences)) ||
			(repeat.EndMode == "OnDate" && (repeat.Until is null || repeat.Until.Value.Date < start.Date || repeat.Until > start.AddYears(10))))
			throw Invalid("Select an end date within ten years or an occurrence count from 1 to 400.");
		if (!Matches(start.Date, start.Date, repeat))
			throw Invalid("The start date does not match the repeat pattern. Choose a matching start date.");
		return zone;
	}

	internal static IEnumerable<SchoolScheduleSlot> Expand(SchoolScheduleInput form, TimeZoneInfo zone, DateTime through,
		DateTime? from = null)
	{
		if (form.StartLocal is not { } start || form.EndLocal is not { } end) yield break;
		start = AsLocal(form.AllDay ? start.Date : start);
		end = AsLocal(form.AllDay ? end.Date.AddDays(1) : end);
		var duration = end - start;
		var repeat = form.Repeat;
		var lastDate = repeat?.EndMode == "OnDate" && repeat.Until is { } until && until.Date < through.Date
			? until.Date : through.Date;
		var count = 0;
		for (var date = start.Date; date <= lastDate; date = date.AddDays(1))
		{
			if (repeat is not null && !Matches(date, start.Date, repeat)) continue;
			count++;
			if (from is null || date >= from.Value.Date)
			{
				var local = date.Add(start.TimeOfDay);
				var slotStart = Offset(local, zone);
				var slotEnd = Offset(slotStart.DateTime.Add(duration), zone);
				yield return new SchoolScheduleSlot(Key(date), slotStart, slotEnd > slotStart ? slotEnd : slotStart.Add(duration));
			}
			if (repeat is null || (repeat.EndMode == "After" && count >= repeat.Count)) yield break;
		}
	}

	internal static string Key(DateTime date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

	private static bool Matches(DateTime date, DateTime start, SchoolScheduleRepeat repeat)
	{
		var days = (date - start).Days;
		var months = (date.Year - start.Year) * 12 + date.Month - start.Month;
		return repeat.Frequency switch
		{
			"Daily" => days % repeat.Interval == 0,
			"Weekdays" => date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
			"Weekly" => ((days + ((int)start.DayOfWeek + 6) % 7) / 7) % repeat.Interval == 0 && repeat.Days.Contains((int)date.DayOfWeek),
			"Monthly" => months % repeat.Interval == 0 && MatchesMonth(date, start, repeat),
			"Yearly" => (date.Year - start.Year) % repeat.Interval == 0 && date.Month == start.Month && MatchesMonth(date, start, repeat),
			_ => false
		};
	}

	private static bool MatchesMonth(DateTime date, DateTime start, SchoolScheduleRepeat repeat)
	{
		var daysInMonth = DateTime.DaysInMonth(date.Year, date.Month);
		return repeat.MonthPattern switch
		{
			"LastDay" => date.Day == daysInMonth,
			"Weekday" => (int)date.DayOfWeek == repeat.Weekday && (repeat.Ordinal == -1
				? date.Day + 7 > daysInMonth : (date.Day - 1) / 7 + 1 == repeat.Ordinal),
			_ => date.Day == start.Day
		};
	}

	private static DateTime AsLocal(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Unspecified);

	private static DateTimeOffset Offset(DateTime local, TimeZoneInfo zone)
	{
		local = AsLocal(local);
		// Advance across a daylight-saving gap for a later occurrence.
		while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
		return new DateTimeOffset(local, zone.GetUtcOffset(local));
	}

	internal static UserFriendlyException Invalid(string message) => new(message, "Communication:InvalidSchoolSchedule");
}
