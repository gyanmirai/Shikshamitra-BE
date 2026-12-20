using System;
using System.Globalization;

namespace ShikshaMitra.HR.AttendanceAndLeaves.AttendanceTracking;

public static class AttendanceTrackingDate
{
	private static readonly string[] Formats =
		["dd-MM-yyyy", "d-M-yyyy", "yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy"];

	public static bool IsValid(string? value) => TryParse(value, out _);

	public static bool TryParse(string? value, out DateTime date) =>
		DateTime.TryParseExact(value, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
