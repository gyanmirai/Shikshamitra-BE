using System;
using System.Collections.Generic;
using System.Globalization;

namespace ShikshaMitra.Students.Records;

internal static class StudentSummaryReportDisplay
{
	internal static bool IsNumericColumn(string column) => column is "Active Students" or "Capacity" or "Occupied Seats" or "Available Seats" or
		"Students" or "Age (Years)" or "Male" or "Female" or "Other" or "Not Recorded" or "Total" or "Issue Count";

	internal static Dictionary<string, string?> TotalsRow(List<string> columns, long total, Dictionary<string, int>? summary)
	{
		var row = new Dictionary<string, string?> { [columns[0]] = "Grand total" };
		foreach (var column in columns)
		{
			if (column.Equals("Active students", StringComparison.OrdinalIgnoreCase) || column is "Students" or "Total")
				row[column] = total.ToString(CultureInfo.InvariantCulture);
			else if (column == "Percentage") row[column] = total == 0 ? "0%" : "100%";
			else if (summary != null && column is "Male" or "Female" or "Other" or "Not Recorded" or "Occupied Seats" or "Available Seats")
				row[column] = summary.GetValueOrDefault(column).ToString(CultureInfo.InvariantCulture);
			else if (column == "Capacity" && summary != null) row[column] = summary.GetValueOrDefault("Total Capacity").ToString(CultureInfo.InvariantCulture);
			else if (column == "Occupancy %" && summary?.GetValueOrDefault("Total Capacity") is > 0 and var capacity)
				row[column] = (100m * summary.GetValueOrDefault("Occupied Seats") / capacity).ToString("0.##", CultureInfo.InvariantCulture) + "%";
		}
		return row;
	}
}
