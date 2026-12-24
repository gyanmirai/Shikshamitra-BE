using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Reports;
using ShikshaMitra.Common;
using ShikshaMitra.Common.Excel;
using ShikshaMitra.Common.Excel.Elements;
using ShikshaMitra.Students.Records;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Attendance;

public class AttendanceRegisterExportService(AttendanceRegisterQueryService register, AttendanceDailyStrengthReportReader dailyStrength,
	AttendanceMonthlyStrengthReportReader monthlyStrength, AttendanceStrengthReportDimensions dimensions,
	AcademicReportIdentityService identity, AcademicPdfService pdf, IExcelService excel) : ITransientDependency
{
	internal const string ReportType = "EligibleRegister";
	internal const string JobPrefix = "Attendance:";
	internal const string JobType = JobPrefix + ReportType;
	internal const string Title = "Eligible Attendance Register";
	internal const string Pdf = "pdf";
	internal const string Excel = "excel";
	internal const string Invalid = "Students:Attendance:InvalidReportExport";
	internal const string AuthorityChanged = "Students:Attendance:ReportAuthorityChanged";
	internal const string NotReady = "Students:Attendance:ReportNotReady";
	internal const string ReportFailed = "Students:Attendance:ReportFailed";
	internal const string TooLarge = "Students:Attendance:ReportTooLarge";
	internal const string NoRows = "Students:Attendance:ReportNoRows";
	private static readonly string[] Columns = ["Roll no.", "Student", "Expected days", "Recorded days", "Unmarked days",
		"Present credit", "Attendance", "Completion", "State"];
	internal static readonly AttendanceReportDefinition[] Definitions =
	[
		new(ReportType, JobType, Title, "eligible-attendance-register", Title),
		new("DailyStrengthAttendanceSummary", JobPrefix + "DailyAttendance", "Daily Strength & Attendance Summary",
			"daily-strength-attendance-summary", "Daily Strength Attendance", AttendanceReportPeriod.Day),
		new("DailyStrengthGenderSummary", JobPrefix + "DailyGender", "Daily Strength & Gender Summary",
			"daily-strength-gender-summary", "Daily Strength by Gender", AttendanceReportPeriod.Day, Gender: true),
		new("MonthlyStrengthAttendanceSummary", JobPrefix + "MonthlyAttendance", "Monthly Strength & Attendance Summary",
			"monthly-strength-attendance-summary", "Monthly Strength Attendance", AttendanceReportPeriod.Month, MonthlyAttendance: true),
		new("MonthlyStrengthSummary", JobPrefix + "MonthlyStrength", "Monthly Strength Summary",
			"monthly-strength-summary", "Monthly Strength", AttendanceReportPeriod.Month),
		new("MonthlyStrengthSummaryDateRange", JobPrefix + "MonthlyStrengthRange", "Monthly Strength Summary (Date Range)",
			"monthly-strength-summary-date-range", "Monthly Strength Date Range", AttendanceReportPeriod.MonthRange)
	];

	internal static AttendanceReportDefinition Definition(string? reportType) => Definitions.FirstOrDefault(definition =>
		definition.ReportType == (reportType ?? ReportType)) ?? throw new BusinessException(Invalid);

	internal static void Normalize(AttendanceReportRequest input, AttendanceReportDefinition definition)
	{
		if (input.AcademicYearId == Guid.Empty || input.StartDate == default || input.EndDate == default ||
			(definition.Summary && input.BelowTargetOnly) ||
			(definition.Daily && input.StartDate.Date != input.EndDate.Date) ||
			(input.Gender != null && (!definition.Monthly || input.Gender is not ("Male" or "Female" or "Other" or "NotRecorded"))))
			throw new BusinessException(Invalid);
		if (definition.SingleMonth && (input.StartDate.Year != input.EndDate.Year || input.StartDate.Month != input.EndDate.Month ||
			input.StartDate.Day != 1 || input.EndDate.Day != DateTime.DaysInMonth(input.EndDate.Year, input.EndDate.Month)))
			throw new BusinessException(Invalid);
		input.StartDate = input.StartDate.Date;
		input.EndDate = input.EndDate.Date;
		AttendanceEnhancedReport.Normalize(input, definition);
		// Eligible Register jobs created before the daily reports have no discriminator in their saved request.
		input.ReportType = definition.Summary ? definition.ReportType : null;
	}

	internal static AttendanceRegisterExportInput ReadRequest(StudentRecordReportJob job) =>
		JsonSerializer.Deserialize<AttendanceRegisterExportInput>(job.RequestJson, StudentRecordPayloadService.JsonOptions)!;

	internal async Task<string> CaptureAsync(AttendanceRegisterExportInput input)
	{
		var paths = await register.GetExportPathsAsync(input);
		return StudentRecordPayloadService.Hash(JsonSerializer.Serialize(paths.OrderBy(path => path.Standard)
			.ThenBy(path => path.Division).Select(path => new { path.Standard, path.Division })));
	}

	internal async Task EnsureSubjectsAsync(AttendanceRegisterExportInput input, Guid[] subjects)
	{
		var definition = Definition(input.ReportType);
		await register.EnsureExportSubjectsAsync(input, subjects, definition.SingleMonth);
		if (definition.Gender || input.Gender != null || input.Criteria is { Genders.Length: > 0 } || input.Criteria != null && !definition.Summary)
			await dimensions.EnsureGenderVisibleAsync(input.AcademicYearId, subjects);
	}

	internal async Task EnsureHasRowsAsync(AttendanceRegisterExportInput input, AttendanceReportDefinition definition)
	{
		if (input.Criteria != null)
		{
			if ((await ReadReportAsync(input, definition)).Rows.Count == 0) throw new BusinessException(NoRows);
		}
		else if (definition.Summary)
		{
			if ((await ReadSummaryAsync(input, definition)).Rows.Count == 0) throw new BusinessException(NoRows);
		}
		else
		{
			var preview = await register.ReadAsync(input);
			if (preview.TotalCount == 0 || preview.Rows.Count == 0) throw new BusinessException(NoRows);
		}
	}

	internal async Task<AttendanceReportPreviewDto> PreviewAsync(AttendanceReportRequest input, AttendanceReportDefinition definition)
	{
		var data = await ReadReportAsync(input, definition);
		var rows = data.Rows.Skip(input.SkipCount).Take(Math.Clamp(input.MaxResultCount, 1, 100)).Select(row => ToDisplayRow(data.Columns, row)).ToList();
		if (input.Criteria != null) rows = ReportDateTimeDisplay.FormatRows(rows, data.Columns.Select(column => (column, column)));
		return new() { Columns = data.Columns, TotalCount = data.Rows.Count, Rows = rows, Summary = data.Summary };
	}

	internal async Task<AttendanceExportData> ReadAsync(AttendanceRegisterExportInput input)
	{
		var definition = Definition(input.ReportType);
		AttendanceExportData data;
		if (definition.Summary || input.Criteria != null) data = await ReadReportAsync(input, definition);
		else
		{
			var rows = await register.ReadExportRowsAsync(input, maxRows: 100_000);
			data = new(Columns, rows.Select(Values).ToList(), rows.Select(row => row.EnrollmentId).ToArray());
		}
		return data.Rows.Count > 0 ? data : throw new BusinessException(NoRows);
	}

	private Task<AttendanceExportData> ReadSummaryAsync(AttendanceReportRequest input, AttendanceReportDefinition definition) =>
		definition.Daily ? dailyStrength.ReadAsync(input, definition.Gender) : monthlyStrength.ReadAsync(input, definition);

	private async Task<AttendanceExportData> ReadReportAsync(AttendanceReportRequest input, AttendanceReportDefinition definition)
	{
		if (input.Criteria is not { } criteria) return await ReadSummaryAsync(input, definition);
		if (definition.Summary) return AttendanceEnhancedReport.Summarize(await ReadSummaryAsync(input, definition), criteria, definition);
		await dimensions.EnsureGenderVisibleAsync(input.AcademicYearId, []);
		var rows = (await register.ReadExportRowsAsync(input, 100_000)).Where(row => AttendanceEnhancedReport.RegisterMatches(row, criteria)).ToList();
		if (criteria.Genders.Length > 0)
		{
			var genders = await dimensions.ReadGendersAsync(rows.Select(row => row.StudentId).Distinct().ToArray(), input.AcademicYearId);
			rows = rows.Where(row => AttendanceEnhancedReport.GenderMatches(criteria.Genders, genders.GetValueOrDefault(row.StudentId))).ToList();
		}
		var gr = await dimensions.ReadGrNumbersAsync(input.AcademicYearId, rows.Select(row => row.StudentId).Distinct().ToArray());
		var labels = await dimensions.ReadLabelsAsync(rows.SelectMany(row => row.ReportDivisionIds).Distinct().ToArray());
		var values = rows.Select(row =>
		{
			var placements = row.ReportDivisionIds.Where(labels.ContainsKey).Select(id => labels[id]).ToArray();
			string Join(Func<AttendanceStrengthDivisionLabel, string> field) => string.Join(", ", placements.Select(field).Distinct().Order(StringComparer.OrdinalIgnoreCase));
			return new object?[] { gr.GetValueOrDefault(row.StudentId), row.FullName, Join(label => label.BoardName), Join(label => label.MediumName),
				Join(label => label.ClassName), Join(label => label.DivisionName), row.RollNo, row.ExpectedDays, row.RecordedDays, row.PresentDays, row.RecordedDays - row.PresentDays, row.MissingDays, row.PresentCredit,
				row.Percentage is { } percentage ? $"{percentage.ToString("0.00", CultureInfo.InvariantCulture)}%" : "Not Available",
				AttendanceEnhancedReport.RegisterRecording(row), AttendanceEnhancedReport.RegisterAttendance(row) };
		}).ToList();
		return new(AttendanceEnhancedReport.RegisterColumns, values, rows.Select(row => row.EnrollmentId).ToArray(), AttendanceEnhancedReport.RegisterTotals(rows));
	}

	internal async Task<AcademicReportPreviewDto> PreparePdfAsync(AttendanceRegisterExportInput input)
	{
		var paths = input.Criteria == null ? null : await register.GetExportPathsAsync(input);
		var report = new AcademicReportPreviewDto
		{
			ReportType = Definition(input.ReportType).DisplayTitle(input.Criteria != null),
			NormalizedFilters = new()
			{
				AcademicYearId = input.AcademicYearId,
				ClassIds = paths?.Select(path => path.Standard).Distinct().ToList() ?? (input.StandardId is { } standard ? [standard] : null),
				DivisionIds = paths?.Select(path => path.Division).Distinct().ToList() ?? (input.DivisionId is { } division ? [division] : null)
			}
		};
		await identity.PrepareAsync(report, input.BoardId, input.EducationMediumId);
		return report;
	}

	internal byte[] Render(AttendanceRegisterExportInput input, AttendanceExportData data, AcademicReportPreviewDto? branding)
	{
		var definition = Definition(input.ReportType);
		var (scopeLabel, range) = definition.Period switch
		{
			AttendanceReportPeriod.Day => ("Date", input.StartDate.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)),
			AttendanceReportPeriod.Month => ("Month", input.StartDate.ToString("yyyy-MM", CultureInfo.InvariantCulture)),
			_ => ("Date range", FormattableString.Invariant($"{input.StartDate:dd-MM-yyyy} to {input.EndDate:dd-MM-yyyy}"))
		};
		var gender = input.Criteria is { Genders.Length: > 0 } criteria ? string.Join(", ", criteria.Genders.Select(value => value == "NotRecorded" ? "Not Recorded" : value)) : input.Gender == "NotRecorded" ? AttendanceStrengthReportDimensions.NotRecorded : input.Gender;
		var displayRows = data.Rows.Select(row => data.Columns.Zip(row, (column, value) =>
			value is string text ? ReportDateTimeDisplay.FormatCell(column, text) : value).ToArray());
		if (input.Format == Excel)
		{
			var table = new List<ExcelRow> { ExcelRowFor(data.Columns) };
			table.AddRange(displayRows.Select(ExcelRowFor));
			var scope = new List<ExcelRow> { ExcelRowFor([scopeLabel, range]) };
			if (gender != null) scope.Add(ExcelRowFor(["Gender", gender]));
			if (definition.MonthlyAttendance) scope.Add(ExcelRowFor(["Attendance counts", "Student-days"]));
			if (input.Criteria is { } filters)
			{
				if (filters.AttendanceStatuses.Length > 0) scope.Add(ExcelRowFor(["Attendance Status", string.Join(", ", filters.AttendanceStatuses)]));
				if (filters.RecordingStatuses.Length > 0) scope.Add(ExcelRowFor(["Recording Status", string.Join(", ", filters.RecordingStatuses)]));
			}
			if (data.Summary != null) scope.AddRange(data.Summary.Select(item => ExcelRowFor([item.Key, item.Value])));
			scope.Add(ExcelRowFor(["Assigned classes only", input.AssignedClassesOnly]));
			return excel.GenerateExcelAsBytes(new ExcelDocument
			{
				Sheets = [new() { SheetName = input.Criteria == null ? definition.SheetName : definition.DisplayTitle(true), Rows = table }, new() { SheetName = "Report scope", Rows = scope }]
			});
		}

		var report = branding ?? throw new BusinessException(Invalid);
		report.TotalCount = data.Rows.Count;
		report.Columns = data.Columns.Select(label => new AcademicReportColumnDto { Id = label, Label = label }).ToList();
		report.Rows = displayRows.Select(row => ToDisplayRow(data.Columns, row)).ToList();
		var subtitle = gender == null ? $"Attendance Report • {range}" : $"Attendance Report • {range} • {gender}";
		if (definition.MonthlyAttendance) subtitle += " • Attendance counts in student-days";
		if (data.Summary != null)
		{
			var totals = new Dictionary<string, decimal>();
			foreach (var (label, value) in data.Summary)
				if (decimal.TryParse(value.TrimEnd('%'), NumberStyles.Number, CultureInfo.InvariantCulture, out var number)) totals[label] = number;
			if (input.Criteria is { } filters)
			{
				var descriptions = new List<string>();
				if (filters.AttendanceStatuses.Length > 0) descriptions.Add($"Attendance Status: {string.Join(", ", filters.AttendanceStatuses)}");
				if (filters.RecordingStatuses.Length > 0) descriptions.Add($"Recording Status: {string.Join(", ", filters.RecordingStatuses)}");
				report.FilterSummary = string.Join(" • ", descriptions);
			}
			return pdf.GenerateScopedTabularReportPdf(report, subtitle, totals);
		}
		return pdf.GenerateTabularReportPdf(report, subtitle, []);
	}

	private static object?[] Values(AttendanceSummaryDto row) =>
	[
		row.RollNo, row.FullName, row.ExpectedDays, row.RecordedDays, row.MissingDays, row.PresentCredit,
		row.Percentage is { } percentage ? $"{percentage.ToString("0.00", CultureInfo.InvariantCulture)}%" : "—",
		FormattableString.Invariant($"{row.RecordedDays}/{row.ExpectedDays}"),
		row.IsProvisional ? "Provisional" : row.ExpectedDays == 0 ? "Not expected" : "Complete"
	];

	private static ExcelRow ExcelRowFor(IEnumerable<object?> values) =>
		new() { Cells = values.Select(value => new ExcelCell { Value = value ?? string.Empty }).ToList() };

	private static Dictionary<string, string?> ToDisplayRow(string[] columns, object?[] row) => columns.Zip(row).ToDictionary(pair => pair.First,
		pair => pair.Second is null ? null : Convert.ToString(pair.Second, CultureInfo.InvariantCulture));
}

internal enum AttendanceReportPeriod { Register, Day, Month, MonthRange }

internal sealed record AttendanceReportDefinition(string ReportType, string JobType, string Title, string FileStem, string SheetName,
	AttendanceReportPeriod Period = AttendanceReportPeriod.Register, bool Gender = false, bool MonthlyAttendance = false)
{
	public bool Summary => Period != AttendanceReportPeriod.Register;
	public bool Daily => Period == AttendanceReportPeriod.Day;
	public bool Monthly => Period is AttendanceReportPeriod.Month or AttendanceReportPeriod.MonthRange;
	public bool SingleMonth => Period == AttendanceReportPeriod.Month;
	internal string DisplayTitle(bool enhanced) => !enhanced ? Title : ReportType switch
	{
		"EligibleRegister" => "Student Attendance Register", "DailyStrengthAttendanceSummary" => "Daily Attendance Summary",
		"DailyStrengthGenderSummary" => "Daily Attendance by Gender", "MonthlyStrengthAttendanceSummary" => "Monthly Attendance Summary",
		"MonthlyStrengthSummary" => "Monthly Student Strength", _ => "Student Strength Trend"
	};
	internal string DisplayFileStem(bool enhanced) => enhanced ? DisplayTitle(true).ToLowerInvariant().Replace(' ', '-') : FileStem;
}

internal sealed record AttendanceExportData(string[] Columns, List<object?[]> Rows, Guid[] Subjects, Dictionary<string, string>? Summary = null);
