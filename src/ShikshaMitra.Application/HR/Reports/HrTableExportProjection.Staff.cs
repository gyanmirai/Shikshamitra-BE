using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace ShikshaMitra.HR.Reports;

public static partial class HrTableExportProjection
{
	private readonly partial struct ExportRow
	{
		private object? Employee(string field, DateOnly? schoolToday) => field switch
		{
			"fullName" => StaffName(),
			"isTeaching" => Get(field) is true ? "Teaching" : "Non-teaching",
			"roleValue" => Get("roleName"),
			"genderValue" => Get("gender"),
			"doi" => Get("doj"),
			"shiftName" => Get("shift.name"),
			"organization" => Strings("organizationNames", ", "),
			"statusValue" => EmploymentStatus(schoolToday),
			_ => Get(field)
		};

		private string StaffName() => Join(Text("fullName"), Text("employeeIdentifier"));

		private string EmploymentStatus(DateOnly? schoolToday)
		{
			var status = Text("status");
			if (status == "0" && schoolToday.HasValue)
			{
				var start = Text("doj");
				if (start.Length >= 10 && DateOnly.TryParse(start.AsSpan(0, 10), out var joining) && joining > schoolToday)
					return "Upcoming";
			}

			return status switch
			{
				"0" => "Active",
				"1" => "Inactive",
				"2" => "Left",
				"3" => "Retired",
				_ => status
			};
		}

		private object? IdentityCard(string field)
		{
			if (field == "fullName") return StaffName();
			if (field != "readiness") return Get(field);

			var missing = new List<string>();
			if (string.IsNullOrWhiteSpace(Text("thumbnailPicture"))) missing.Add("Photo");
			if (string.IsNullOrWhiteSpace(Text("mobileNo"))) missing.Add("Phone");
			if (string.IsNullOrWhiteSpace(Text("designation"))) missing.Add("Role");
			if (string.IsNullOrWhiteSpace(Text("employeeIdentifier"))) missing.Add("Code");
			return missing.Count == 0 ? "Ready" : string.Join(", ", missing);
		}

		private object? Onboarding(string field)
		{
			if (field == "position") return Join(Text("positionAppliedFor"), Text("workAssignmentDisplay"));
			if (field != "candidate") return Get(field);

			var name = Text("fullName");
			var contact = Text("email");
			if (contact.Length == 0) contact = Text("mobileNo");
			if (contact.Length == 0) contact = Text("applicationNumber");
			return Join(name.Length == 0 ? "Candidate" : name, contact);
		}

		private string? DocumentTypes() =>
			_row.TryGetProperty("documentTypes", out var formats)
				? string.Join(", ", formats.EnumerateArray().Select(x => x.ToString() switch
				{
					"0" => "Jpg",
					"1" => "Jpeg",
					"2" => "Png",
					"3" => "Docx",
					"4" => "Pdf",
					"5" => "Xlsx",
					var other => other
				}))
				: null;

		private object? Performance(string field)
		{
			if (field is not ("sections" or "weight")) return Get(field);
			if (!_row.TryGetProperty("sections", out var sections)) return null;

			return field == "weight"
				? sections.EnumerateArray().Sum(x => x.GetProperty("weight").GetDecimal())
				: string.Join("; ", sections.EnumerateArray().Select(x =>
					$"{x.GetProperty("name").GetString()}: {x.GetProperty("weight")}% {SqaaDomain(x)}"));
		}

		private object? ReportHistory(string field)
		{
			if (field == "status" && Get("isExpired") is true) return "Expired";
			if (field != "period") return Get(field);

			var from = Text("parameters.fromDate");
			return from.Length == 0 ? "Current records" : $"{from} to {Text("parameters.toDate")}";
		}
	}
}
