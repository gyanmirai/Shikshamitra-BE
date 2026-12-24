using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ShikshaMitra.Common;

/// <summary>Formats temporal report cells for files without changing the source values used by queries.</summary>
internal static class ReportDateTimeDisplay
{
	private const string DateFormat = "dd-MM-yyyy";
	private const string DateTimeFormat = "dd-MM-yyyy h:mm tt";
	private const string TimeFormat = "h:mm tt";
	private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
	private static readonly HashSet<string> TemporalColumns = new(StringComparer.OrdinalIgnoreCase)
	{
		"Date", "Date of birth", "Assignment as of", "Start", "End", "Expected arrival", "Service date",
		"Boarded at", "Dropped off at", "Planned start", "Planned end", "Started at", "Completed at",
		"Submitted", "Reviewed", "Effective start", "Effective from", "Effective to", "Issue date", "Expiry date",
		"Next service", "Licence expiry", "Period from", "Period to", "Pricing date", "Model effective from",
		"Stop fare effective from", "Approved date (UTC)", "Service start", "Service end (exclusive)",
		"Fare effective from", "Status date", "Demand date", "Due date", "Balance date", "Requested", "Effective",
		"Last UDISE export", "Exit date", "Activation date", "Inquiry date", "Next follow-up", "Started date",
		"Submitted date", "Decision date", "Finalized date", "Activated date", "Last action date", "Opening date",
		"Closing date", "Week Starting", "Birthday Date"
	};
	private static readonly string[] InputDateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", DateFormat];
	private static readonly string[] InputWallClockFormats =
	[
		"yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
		"yyyy-MM-dd'T'HH:mm:ss", "dd/MM/yyyy HH:mm", "dd/MM/yyyy h:mm tt", "dd-MM-yyyy HH:mm"
	];
	private static readonly string[] InputOffsetFormats = ["O", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mm:ssK"];
	private static readonly string[] InputTimeFormats = ["HH:mm", "HH:mm:ss"];

	internal static string? FormatCell(string? column, string? value)
	{
		if (column == null || value == null || !TemporalColumns.Contains(column)) return value;
		if (DateOnly.TryParseExact(value, InputDateFormats, Culture, DateTimeStyles.None, out var date))
			return date.ToString(DateFormat, Culture);
		const string rangeSeparator = " to ";
		var rangeIndex = value.IndexOf(rangeSeparator, StringComparison.Ordinal);
		if (rangeIndex >= 0 && DateOnly.TryParseExact(value[..rangeIndex], InputDateFormats, Culture, DateTimeStyles.None, out var from) &&
			DateOnly.TryParseExact(value[(rangeIndex + rangeSeparator.Length)..], InputDateFormats, Culture, DateTimeStyles.None, out var to))
			return $"{from.ToString(DateFormat, Culture)}{rangeSeparator}{to.ToString(DateFormat, Culture)}";
		// Explicit offsets carry provenance. Keep the supplied clock and offset rather than using the server's local timezone.
		var timeSeparator = value.IndexOf('T');
		if (timeSeparator >= 0 && (value.EndsWith('Z') || value.IndexOf('+', timeSeparator) >= 0 || value.IndexOf('-', timeSeparator) >= 0) &&
			DateTimeOffset.TryParseExact(value, InputOffsetFormats, Culture, DateTimeStyles.None, out var timestamp))
			return $"{timestamp.ToString(DateTimeFormat, Culture)} {timestamp.ToString("zzz", Culture)}";
		if (DateTime.TryParseExact(value, InputWallClockFormats, Culture, DateTimeStyles.None, out var localTimestamp))
			return localTimestamp.ToString(DateTimeFormat, Culture);
		if (TimeOnly.TryParseExact(value, InputTimeFormats, Culture, DateTimeStyles.None, out var time))
			return time.ToString(TimeFormat, Culture);
		return value;
	}

	internal static List<Dictionary<string, string?>> FormatRows(List<Dictionary<string, string?>> rows,
		IEnumerable<(string Key, string Label)> columns)
	{
		var temporal = columns.Where(column => TemporalColumns.Contains(column.Label) || column.Label == "Value").ToArray();
		if (temporal.Length == 0) return rows;
		return rows.Select(row =>
		{
			Dictionary<string, string?>? displayRow = null;
			foreach (var (key, label) in temporal)
			{
				if (!row.TryGetValue(key, out var value)) continue;
				var formatted = FormatCell(label == "Value" ? row.GetValueOrDefault("Field") : label, value);
				if (formatted != value) (displayRow ??= new(row))[key] = formatted;
			}
			return displayRow ?? row;
		}).ToList();
	}
}
