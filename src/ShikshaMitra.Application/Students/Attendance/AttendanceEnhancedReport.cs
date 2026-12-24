using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Volo.Abp;

namespace ShikshaMitra.Students.Attendance;

internal static class AttendanceEnhancedReport
{
	internal static readonly string[] RegisterColumns = ["GR Number", "Student", "Board", "Medium", "Class", "Division", "Roll Number",
		"Expected Days", "Recorded Days", "Present Days", "Absent Days", "Unmarked Days", "Present Credit", "Attendance %", "Recording Status", "Attendance Status"];
	internal static bool GenderMatches(string[] selection, string? gender) => selection.Contains(gender == null || gender == AttendanceStrengthReportDimensions.NotRecorded ? "NotRecorded" : gender);
	internal static string RegisterRecording(AttendanceSummaryDto row) => row.IsProvisional ? "Provisional" : row.ExpectedDays == 0 ? "Not Expected" : "Complete";
	internal static string RegisterAttendance(AttendanceSummaryDto row) => row.Percentage == null ? "Not Available" : row.IsProvisional || row.MissingDays > 0 ? "Provisional" : row.IsBelowThreshold ? "Below Target" : "Meets Target";

	internal static void Normalize(AttendanceReportRequest request, AttendanceReportDefinition definition)
	{
		if (request.Criteria is not { } criteria) return;
		if (request.Gender != null || request.BelowTargetOnly || request.BoardId.HasValue || request.EducationMediumId.HasValue || request.StandardId.HasValue || request.DivisionId.HasValue)
			throw new BusinessException(AttendanceRegisterExportService.Invalid);
		criteria.BoardIds = ValidateIds(criteria.BoardIds);
		criteria.MediumIds = ValidateIds(criteria.MediumIds);
		criteria.ClassIds = ValidateIds(criteria.ClassIds);
		criteria.DivisionIds = ValidateIds(criteria.DivisionIds);
		criteria.Genders = Validate(criteria.Genders, ["Male", "Female", "Other", "NotRecorded"]);
		var strengthOnly = definition.Summary && !definition.Daily && !definition.MonthlyAttendance;
		criteria.AttendanceStatuses = Validate(criteria.AttendanceStatuses, strengthOnly ? [] : definition.Summary
			? ["Present", "Absent", "ApprovedLeave", "Unmarked"] : ["BelowTarget", "MeetsTarget", "Provisional", "NotAvailable"]);
		criteria.RecordingStatuses = Validate(criteria.RecordingStatuses, strengthOnly ? [] : definition.Summary
			? ["NoUnmarked", "HasUnmarked"] : ["Complete", "Provisional", "NotExpected"]);
	}

	private static Guid[] ValidateIds(Guid[]? values)
	{
		if (values is { Length: > 1000 } || values?.Contains(Guid.Empty) == true) throw new BusinessException(AttendanceRegisterExportService.Invalid);
		return values?.Distinct().Order().ToArray() ?? [];
	}

	private static string[] Validate(string[]? values, string[] allowed)
	{
		if (values is { Length: > 20 } || values?.Any(value => !allowed.Contains(value)) == true) throw new BusinessException(AttendanceRegisterExportService.Invalid);
		return values?.Distinct().Order(StringComparer.Ordinal).ToArray() ?? [];
	}

	internal static bool RegisterMatches(AttendanceSummaryDto row, AttendanceReportCriteria criteria) =>
		Matches(criteria.AttendanceStatuses, RegisterAttendance(row)) && Matches(criteria.RecordingStatuses, RegisterRecording(row));
	private static bool Matches(string[] selected, string value) => selected.Length == 0 || selected.Contains(value.Replace(" ", ""));

	internal static AttendanceExportData Summarize(AttendanceExportData data, AttendanceReportCriteria criteria, AttendanceReportDefinition definition)
	{
		var columns = data.Columns;
		var divisionIndex = Array.IndexOf(columns, "Division");
		var attendance = definition.Daily || definition.MonthlyAttendance;
		var filtered = criteria.AttendanceStatuses.Length > 0 || criteria.RecordingStatuses.Length > 0;
		var present = Array.IndexOf(columns, "Present");
		var absent = Array.IndexOf(columns, "Absent");
		var leave = Array.IndexOf(columns, "Approved leave");
		var unmarked = Array.IndexOf(columns, "Unmarked");
		var rows = data.Rows;
		bool IsDetail(object?[] row) => !Equals(row[divisionIndex], "Class total");
		string Recording(object?[] row) => Number(row, unmarked) > 0 ? "Has Unmarked" : "No Unmarked";
		if (filtered) rows = rows.Where(row => IsDetail(row) && Matches(criteria.RecordingStatuses, Recording(row)) &&
			(criteria.AttendanceStatuses.Length == 0 || criteria.AttendanceStatuses.Any(status => Number(row, status switch
			{
				"Present" => present, "Absent" => absent, "ApprovedLeave" => leave, _ => unmarked
			}) > 0))).ToList();
		var details = rows.Where(IsDetail).ToList();
		var totals = new Dictionary<string, string>();
		double Sum(int index) => details.Sum(row => Number(row, index));
		if (definition.Daily) totals["Total Students"] = Format(Sum(Array.IndexOf(columns, "Strength")));
		else
		{
			var month = Array.IndexOf(columns, "Month");
			var opening = Array.IndexOf(columns, "Opening strength");
			var closing = Array.IndexOf(columns, "Closing strength");
			var snapshots = (filtered ? details : rows.Where(row => !IsDetail(row)).ToList()).GroupBy(row => (string)row[month]!).OrderBy(group => group.Key).ToList();
			var first = snapshots.FirstOrDefault()?.Sum(row => Number(row, opening)) ?? 0;
			var last = snapshots.LastOrDefault()?.Sum(row => Number(row, closing)) ?? 0;
			totals["Months"] = Format(snapshots.Count);
			totals["Opening Strength"] = Format(first);
			totals["Closing Strength"] = Format(last);
			totals["Net Change"] = Format(last - first);
		}
		if (attendance)
		{
			var suffix = definition.Daily ? "" : " Student-Days";
			if (!definition.Daily) totals["Eligible Student-Days"] = Format(Sum(present) + Sum(absent) + Sum(leave) + Sum(unmarked));
			totals["Present" + suffix] = Format(Sum(present));
			totals["Absent" + suffix] = Format(Sum(absent));
			totals["Approved Leave" + suffix] = Format(Sum(leave));
			totals["Unmarked" + suffix] = Format(Sum(unmarked));
			var denominator = Sum(Array.IndexOf(columns, "Denominator credit"));
			totals["Attendance %"] = Percent(Sum(Array.IndexOf(columns, "Present credit")), denominator);
			rows = rows.Select(row => definition.MonthlyAttendance
				? (object?[])[.. row, Number(row, present) + Number(row, absent) + Number(row, leave) + Number(row, unmarked), Recording(row)]
				: [.. row, Recording(row)]).ToList();
		}
		var enhancedColumns = columns.Select(column => column switch
		{
			"Opening date" => "Opening Date", "Opening strength" => "Opening Strength", "Closing date" => "Closing Date", "Closing strength" => "Closing Strength",
			"Strength" => "Total Students", "Approved leave" => "Approved Leave", "Present credit" => "Present Credit", "Denominator credit" => "Denominator Credit", _ => column
		}).ToArray();
		if (attendance) enhancedColumns = definition.MonthlyAttendance ? [.. enhancedColumns, "Eligible Student-Days", "Recording Status"] : [.. enhancedColumns, "Recording Status"];
		return new(enhancedColumns, rows, data.Subjects, totals);
	}

	internal static Dictionary<string, string> RegisterTotals(List<AttendanceSummaryDto> rows) => new()
	{
		["Total Students"] = Format(rows.Count), ["Below Target"] = Format(rows.Count(row => RegisterAttendance(row) == "Below Target")),
		["Complete"] = Format(rows.Count(row => RegisterRecording(row) == "Complete")), ["Provisional"] = Format(rows.Count(row => RegisterRecording(row) == "Provisional")),
		["Expected Days"] = Format(rows.Sum(row => row.ExpectedDays)), ["Recorded Days"] = Format(rows.Sum(row => row.RecordedDays)),
		["Present Days"] = Format(rows.Sum(row => row.PresentDays)), ["Absent Days"] = Format(rows.Sum(row => row.RecordedDays - row.PresentDays)),
		["Unmarked Days"] = Format(rows.Sum(row => row.MissingDays)), ["Attendance %"] = Percent(rows.Sum(row => row.PresentCredit), rows.Sum(row => row.DenominatorDays))
	};

	private static double Number(object?[] row, int index) => index < 0 || row[index] == null ? 0 : Convert.ToDouble(row[index], CultureInfo.InvariantCulture);
	private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
	private static string Percent(double credit, double denominator) => denominator == 0 ? "Not Available" : $"{(credit * 100 / denominator).ToString("0.00", CultureInfo.InvariantCulture)}%";
}
