using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace ShikshaMitra.HR.Calendar.Events;

// The calendar editor saves local calendar days, not a series of UTC instants.
public sealed class MeetingRecurrence
{
	private readonly DateOnly _first;
	private readonly DateOnly _last;
	private readonly Func<DateOnly, DateOnly, bool> _matches;

	private MeetingRecurrence(DateOnly first, DateOnly last, Func<DateOnly, DateOnly, bool> matches)
		=> (_first, _last, _matches) = (first, last, matches);

	public bool Includes(DateOnly date) => Overlaps(date, date);

	public bool Overlaps(DateOnly from, DateOnly to)
	{
		if (from > to || to < _first || from > _last) return false;
		return from <= _first || _matches(from, to < _last ? to : _last);
	}

	// Direct filters can span years. Jump to the first matching interval instead of expanding days.
	private static bool InInterval(int anchor, long step, DateOnly from, DateOnly to) =>
		from.DayNumber + (step - (from.DayNumber - anchor) % step) % step <= to.DayNumber;

	public static MeetingRecurrence? Parse(string? json, DateOnly first, bool stored = false)
	{
		if (string.IsNullOrWhiteSpace(json)) return null;
		try
		{
			using var document = JsonDocument.Parse(json);
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object) return null;
			var until = Text(root, "repeatUntil");
			if (!DateOnly.TryParseExact(until, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var last))
			{
				// The former date picker serialized local midnight as a UTC timestamp.
				if (!stored || !DateTime.TryParseExact(until, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
					CultureInfo.InvariantCulture, DateTimeStyles.None, out var utc) ||
					utc > DateTime.MaxValue.AddMinutes(-330)) return null;
				last = DateOnly.FromDateTime(utc.AddMinutes(330));
			}
			if (last < first) return null;

			var frequency = Text(root, "repeatFrequency");
			var interval = frequency == "Custom" ? Number(root, "customIntervalCount") : 1;
			if (interval < 1) return null;
			var unit = frequency switch
			{
				"Daily" => "days",
				"Weekly" => "weeks",
				"Monthly" => "months",
				"Custom" => Text(root, "customInterval"),
				_ => null
			};
			return unit switch
			{
				"days" => new(first, last, (from, to) => InInterval(first.DayNumber, interval, from, to)),
				"weeks" => Weekly(root, first, last, interval),
				"months" => Monthly(root, first, last, interval),
				_ => null
			};
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static MeetingRecurrence? Weekly(JsonElement root, DateOnly first, DateOnly last, int interval)
	{
		root.TryGetProperty("customDays", out var days);
		if (Text(root, "repeatFrequency") == "Weekly" &&
			(days.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ||
				(days.ValueKind == JsonValueKind.Array && days.GetArrayLength() == 0)))
			return new(first, last, (from, to) => InInterval(first.DayNumber, 7, from, to));
		if (days.ValueKind != JsonValueKind.Array || days.GetArrayLength() is < 1 or > 7) return null;
		var selected = days.EnumerateArray().Select(day => day.ValueKind == JsonValueKind.String
			? day.GetString() : null).ToHashSet();
		if (selected.Any(day => !IsWeekday(day))) return null;
		// Sunday starts the week in the editor.
		var weekStart = first.DayNumber - (int)first.DayOfWeek;
		var anchors = selected.Select(day => weekStart + (int)Enum.Parse<DayOfWeek>(day!)).ToArray();
		return new(first, last, (from, to) => anchors.Any(anchor => InInterval(anchor, 7L * interval, from, to)));
	}

	private static MeetingRecurrence? Monthly(JsonElement root, DateOnly first, DateOnly last, int interval)
	{
		MeetingRecurrence OnDay(Func<DateOnly, int> dayOfMonth) => new(first, last, (from, to) =>
		{
			var month = new DateOnly(first.Year, first.Month, 1);
			int offset = (from.Year - first.Year) * 12 + from.Month - first.Month;
			int limit = (to.Year - first.Year) * 12 + to.Month - first.Month;
			long next = offset + (long)((interval - offset % interval) % interval);
			for (; next <= limit; next += interval)
			{
				var current = month.AddMonths((int)next);
				int day = dayOfMonth(current);
				if (day > DateTime.DaysInMonth(current.Year, current.Month)) continue;
				var date = current.AddDays(day - 1);
				if (date >= from && date <= to) return true;
			}
			return false;
		});
		var option = Text(root, "monthlyOption");
		if (Text(root, "repeatFrequency") == "Monthly" && string.IsNullOrEmpty(option))
			return OnDay(_ => first.Day);
		if (option == "onDay")
		{
			var day = Number(root, "onDay");
			return day is >= 1 and <= 31 ? OnDay(_ => day) : null;
		}

		var weekday = Text(root, "onTheDay");
		var ordinal = Text(root, "onTheWeek") switch
		{
			"First" => 1, "Second" => 2, "Third" => 3, "Fourth" => 4, "Last" => -1, _ => 0
		};
		if (option != "onThe" || !IsWeekday(weekday) || ordinal == 0) return null;
		int target = (int)Enum.Parse<DayOfWeek>(weekday!);
		return OnDay(month =>
		{
			int firstMatch = 1 + (target - (int)month.DayOfWeek + 7) % 7;
			int weeks = ordinal == -1 ? (DateTime.DaysInMonth(month.Year, month.Month) - firstMatch) / 7 : ordinal - 1;
			return firstMatch + weeks * 7;
		});
	}

	private static bool IsWeekday(string? value) =>
		Enum.TryParse<DayOfWeek>(value, out var day) && Enum.IsDefined(day) && day.ToString() == value;

	private static string? Text(JsonElement root, string key) =>
		root.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

	private static int Number(JsonElement root, string key) =>
		root.TryGetProperty(key, out var field) &&
		int.TryParse(field.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
}
