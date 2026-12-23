using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Volo.Abp;

namespace ShikshaMitra.Communication;

internal static class SchoolScheduleRecurrence
{
	internal const int MaximumOccurrences = 400;

	internal static TimeZoneInfo GetZone(string id)
	{
		if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)) return zone;
		throw Invalid("Select a valid time zone.");
	}

	internal static void ValidateTimingShape(SchoolScheduleInput form, SchoolScheduleInput? published)
	{
		if (form.Kind == "Event" && form.Repeat is not null &&
			published is not { Kind: "Event", Repeat: not null })
			throw Invalid("Events have a single start and end date and time.");
		if (form.AllDay && published is not { AllDay: true })
			throw Invalid("Choose a start and end time.");
		if (form.Kind == "Meeting" && form.StartLocal is { } start && form.EndLocal is { } end &&
			start.Date != end.Date && (published is not
				{ Kind: "Meeting", StartLocal: { } oldStart, EndLocal: { } oldEnd } ||
				end.Date - start.Date != oldEnd.Date - oldStart.Date))
			throw Invalid("A meeting must start and end on the same date.");
	}

	internal static void ValidateFutureTimes(SchoolScheduleInput form, DateTimeOffset now)
	{
		var repeatUntil = form.Repeat is { EndMode: "OnDate" } ? form.Repeat.Until : null;
		if (!form.StartLocal.HasValue && !form.EndLocal.HasValue && !repeatUntil.HasValue) return;
		var zone = GetZone(form.TimeZone);
		if (form.StartLocal is { } start && Offset(start, zone) <= now ||
			form.EndLocal is { } end && Offset(form.AllDay ? end.Date.AddDays(1) : end, zone) <= now)
			throw Invalid("Choose a date and time in the future.");
		if (repeatUntil is { } last && last.Date < TimeZoneInfo.ConvertTime(now, zone).Date)
			throw Invalid("Choose a last repeat date on or after today.");
	}

	internal static void ValidateAcademicYearDates(SchoolScheduleInput form, DateTime yearStart, DateTime yearEnd)
	{
		bool OutsideYear(DateTime? date) => date is { } day && (day.Date < yearStart.Date || day.Date > yearEnd.Date);
		if (OutsideYear(form.StartLocal)) throw Invalid("The start date must be within the academic year.");
		if (OutsideYear(form.EndLocal)) throw Invalid("The end date must be within the academic year.");
		if (form.Repeat is { EndMode: "OnDate" } repeat && OutsideYear(repeat.Until))
			throw Invalid("The last repeat date must be within the academic year.");
	}

	internal static List<SchoolScheduleSlot> MakeAcademicYearDates(SchoolScheduleInput form, DateTime yearStart, DateTime yearEnd)
	{
		ValidateAcademicYearDates(form, yearStart, yearEnd);
		var zone = Validate(form);
		var repeat = form.Repeat;
		var endOfYear = yearEnd.Date.AddDays(1);
		bool EndsWithinYear(SchoolScheduleSlot slot)
		{
			var localEnd = TimeZoneInfo.ConvertTime(slot.End, zone).DateTime;
			return form.AllDay ? localEnd <= endOfYear : localEnd < endOfYear;
		}
		var endsWithYear = repeat?.EndMode is "AcademicYear" or "Never";
		if (endsWithYear && repeat is not null)
		{
			repeat.EndMode = "AcademicYear";
			repeat.Until = yearEnd.Date;
		}
		var candidates = Expand(form, zone, yearEnd.Date);
		if (endsWithYear) candidates = candidates.TakeWhile(EndsWithinYear);
		var dates = candidates.Take(MaximumOccurrences + 1).ToList();
		if (dates.Count > MaximumOccurrences)
			throw Invalid("Choose up to 400 occurrences.");
		if (dates.Any(slot => !EndsWithinYear(slot)) || repeat?.EndMode == "After" && dates.Count != repeat.Count)
			throw Invalid("All occurrences must fit within the academic year. Reduce the repeat count or choose an earlier last date.");
		if (dates.Count > 0 && endsWithYear && repeat is not null)
		{
			// Persist a finite rule so future calendar reads and notifications use the same cutoff.
			repeat.Until = DateTime.ParseExact(dates[^1].Key, "yyyy-MM-dd", CultureInfo.InvariantCulture);
		}
		return dates;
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
		if (repeat.EndMode is not ("OnDate" or "After" or "AcademicYear" or "Never") ||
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
		var lastDate = repeat is { EndMode: "OnDate" or "AcademicYear", Until: { } until } && until.Date < through.Date
			? until.Date : through.Date;
		// Count-limited rules must count from the beginning; other repeat patterns can jump to the requested date.
		var firstDate = repeat is not null && repeat.EndMode != "After" && from is { } fromDate && fromDate.Date > start.Date
			? fromDate.Date : start.Date;
		var count = 0;
		for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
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

	internal static DateTimeOffset Offset(DateTime local, TimeZoneInfo zone)
	{
		local = AsLocal(local);
		// Advance across a daylight-saving gap for a later occurrence.
		while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
		return new DateTimeOffset(local, zone.GetUtcOffset(local));
	}

	internal static BusinessException Invalid(string reason) =>
		new BusinessException(SchoolScheduleErrorCodes.InvalidSchedule, reason).WithData("Reason", reason);
}
