using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace ShikshaMitra.HR.Reports;

public static partial class HrTableExportProjection
{
	private readonly partial struct ExportRow
	{
		private object? LeaveRequest(string field) => field switch
		{
			"name" => Join(Text("name"), Text("employeeIdentifier")),
			"submittedBy" => Get("submittedByName"),
			"employeeName" => Get("name"),
			"organization" => Get("mediumStageName"),
			"reason" => Get("description"),
			_ => Get(field)
		};

		private object? Register(string field) => field switch
		{
			"employeeName" => Join(Text("employeeName"), Text("employeeCode"), Text("educationMediumStageName")),
			"exceptions" => Exceptions(),
			"editability" => Get("locked") is decimal locked && locked > 0
				? $"{Text("editable")} editable; {locked} locked"
				: $"{Text("editable")} editable",
			_ => Get(field)
		};

		private string Exceptions()
		{
			var labels = new List<string>();
			if (Get("absent") is decimal absent && absent > 0) labels.Add($"Absent {absent}");
			if (Get("halfDay") is decimal halfDay && halfDay > 0) labels.Add($"Half day {halfDay}");
			if (Get("missingPunch") is decimal missing && missing > 0) labels.Add($"Missing {missing}");
			if (Get("locked") is decimal locked && locked > 0) labels.Add($"Locked {locked}");
			if (Get("hasExceptions") is not true) labels.Add("Clear");
			return string.Join("; ", labels);
		}

		private object? ManualAttendance(string field) => field switch
		{
			"fullName" => Join(Text("fullName"), Text("employeeCode")),
			"employeeName" => Get("fullName"),
			"attendanceDate" => Get("dateIso"),
			"timeIn" => Get("inTime"),
			"timeOut" => Get("outTime"),
			"status" or "attendanceStatus" => ManualStatus(),
			"errors" or "warnings" => Strings(field, "; "),
			_ => Get(field)
		};

		private object? ManualStatus()
		{
			if (Get("isHoliday") is true) return string.IsNullOrEmpty(Text("holidayWorkReason")) ? "Holiday" : "Worked on holiday";
			return Text("status") is "NotMarked" or "0" ? "Pending" : Get("status");
		}

		private object? Import(string field) => field switch
		{
			"employeeName" when string.IsNullOrWhiteSpace(Text("employeeCode")) => Text("employeeName"),
			"employeeName" => $"{Text("employeeName")} ({Text("employeeCode")})",
			"errors" or "warnings" => Strings(field, "; "),
			"attendanceStatus" => ImportAttendanceStatus(_row),
			_ => Get(field)
		};
	}
}
