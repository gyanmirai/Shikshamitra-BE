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
	private readonly Func<DateOnly, bool> _matches;

	private MeetingRecurrence(DateOnly first, DateOnly last, Func<DateOnly, bool> matches)
		=> (_first, _last, _matches) = (first, last, matches);

	public bool Includes(DateOnly date) =>
		date >= _first && date <= _last && (date == _first || _matches(date));

	public static MeetingRecurrence? Parse(string? json, DateOnly first)
	{
		if (string.IsNullOrWhiteSpace(json)) return null;
		try
		{
			using var document = JsonDocument.Parse(json);
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object ||
				!DateOnly.TryParseExact(Text(root, "repeatUntil"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
					DateTimeStyles.None, out var last) || last < first) return null;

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
				"days" => new(first, last, day => (day.DayNumber - first.DayNumber) % interval == 0),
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
			return new(first, last, day => day.DayOfWeek == first.DayOfWeek);
		if (days.ValueKind != JsonValueKind.Array || days.GetArrayLength() is < 1 or > 7) return null;
		var selected = days.EnumerateArray().Select(day => day.ValueKind == JsonValueKind.String
			? day.GetString() : null).ToHashSet();
		if (selected.Any(day => !IsWeekday(day))) return null;
		// Sunday starts the week in the editor.
		var weekStart = first.DayNumber - (int)first.DayOfWeek;
		return new(first, last, day => (day.DayNumber - weekStart) / 7 % interval == 0 &&
			selected.Contains(day.DayOfWeek.ToString()));
	}

	private static MeetingRecurrence? Monthly(JsonElement root, DateOnly first, DateOnly last, int interval)
	{
		bool ActiveMonth(DateOnly date) =>
			((date.Year - first.Year) * 12 + date.Month - first.Month) % interval == 0;
		var option = Text(root, "monthlyOption");
		if (Text(root, "repeatFrequency") == "Monthly" && string.IsNullOrEmpty(option))
			return new(first, last, date => date.Day == first.Day);
		if (option == "onDay")
		{
			var day = Number(root, "onDay");
			return day is >= 1 and <= 31 ? new(first, last, date => ActiveMonth(date) && date.Day == day) : null;
		}

		var weekday = Text(root, "onTheDay");
		var ordinal = Text(root, "onTheWeek") switch
		{
			"First" => 1, "Second" => 2, "Third" => 3, "Fourth" => 4, "Last" => -1, _ => 0
		};
		if (option != "onThe" || !IsWeekday(weekday) || ordinal == 0) return null;
		return new(first, last, date => ActiveMonth(date) && date.DayOfWeek.ToString() == weekday &&
			(ordinal == -1 ? date.Day + 7 > DateTime.DaysInMonth(date.Year, date.Month) : (date.Day - 1) / 7 + 1 == ordinal));
	}

	private static bool IsWeekday(string? value) =>
		Enum.TryParse<DayOfWeek>(value, out var day) && Enum.IsDefined(day) && day.ToString() == value;

	private static string? Text(JsonElement root, string key) =>
		root.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

	private static int Number(JsonElement root, string key) =>
		root.TryGetProperty(key, out var field) &&
		int.TryParse(field.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
}
