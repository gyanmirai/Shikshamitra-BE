using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Volo.Abp;

namespace ShikshaMitra.HR.Reports;

public class HrReportingResult
{
	public string SchoolName { get; set; } = "";
	public string SchoolAddress { get; set; } = "";
	public List<Guid> EmployeeIds { get; set; } = [];
	public List<string> EmployeeCodes { get; set; } = [];
	public List<Guid> AssignmentIds { get; set; } = [];
	public List<HrReportFieldDto> Columns { get; set; } = [];
	public List<Dictionary<string, object?>> Rows { get; set; } = [];
	public Dictionary<string, decimal?> Totals { get; set; } = [];
	public List<string> Warnings { get; set; } = [];
	public HrReportChartPreviewDto? Chart { get; set; }
}

public static partial class HrReportingEngine
{
	public const int MaximumPopulation = 500000;
	public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
	public static BusinessException Invalid(string message) => new BusinessException(HRErrorCodes.ReportDesignInvalid).WithData("errors", message);
	public static HrReportDatasetDto Validate(HrReportDesignDto d)
	{
		ValidateDefinition(d);
		var dataset = HrReportingCatalogue.Datasets().SingleOrDefault(x => x.Id == d.DataSource) ?? throw Invalid("Choose a supported dataset.");
		if (d.Version != 2 || !dataset.Layouts.Contains(d.Layout)) throw Invalid("Choose a supported definition version and layout.");
		var fields = dataset.Fields.ToDictionary(x => x.Id);
		ValidateColumns(d, fields);
		ValidateSummaries(d, dataset, fields);
		ValidateGroup(d.Filters, fields, 0);
		ValidateSorts(d, fields);
		ValidateParameters(d, dataset);
		ValidateLayout(d, fields);
		ValidateChart(d, fields);
		return dataset;
	}

	private static void ValidateDefinition(HrReportDesignDto d)
	{
		if (d is not { Columns: not null, Filters: not null, Sorts: not null, Groups: not null, Summaries: not null, Parameters: not null }
			|| d.Columns.Any(x => x == null || x.Label == null || string.IsNullOrWhiteSpace(x.Field))
			|| d.Sorts.Any(x => x == null || string.IsNullOrWhiteSpace(x.Field))
			|| d.Summaries.Any(x => x == null || string.IsNullOrWhiteSpace(x.Field))
			|| d.Groups.Any(string.IsNullOrWhiteSpace) || d.Parameters.Any(string.IsNullOrWhiteSpace))
			throw Invalid("Provide a complete report definition.");
		if (JsonSerializer.Serialize(d, Json).Length > 65536) throw Invalid("The template definition exceeds 64 KB. Reduce its filters or labels.");
	}

	private static void ValidateColumns(HrReportDesignDto d, Dictionary<string, HrReportFieldDto> fields)
	{
		if (d.Columns.Count is < 1 or > 60 || d.Columns.Select(x => x.Field).Distinct().Count() != d.Columns.Count)
			throw Invalid("Choose 1 to 60 distinct columns.");
		foreach (var column in d.Columns)
			if (!fields.ContainsKey(column.Field) || column.Label.Length > 128 || column.Format is not ("auto" or "text" or "number" or "money" or "date" or "datetime"))
				throw Invalid("A selected column or format is unsupported.");
		foreach (var column in d.Columns)
			if (column.Format is not ("auto" or "text") && column.Format != fields[column.Field].Type && !(column.Format == "number" && fields[column.Field].Type == "money"))
				throw Invalid("Choose a display format supported by the column's data type.");
	}

	private static void ValidateSummaries(HrReportDesignDto d, HrReportDatasetDto dataset, Dictionary<string, HrReportFieldDto> fields)
	{
		if (d.Groups.Count > 2 || d.Groups.Distinct().Count() != d.Groups.Count || d.Groups.Any(x => !fields.TryGetValue(x, out var f) || !f.Groupable))
			throw Invalid("Choose up to two supported grouping fields.");
		if (d.Layout == "summary" && d.Summaries.Count == 0) throw Invalid("Add at least one summary.");
		if (d.Summaries.Count > 12) throw Invalid("Choose at most 12 summaries.");
		foreach (var s in d.Summaries)
			if (!fields.TryGetValue(s.Field, out var f) || !dataset.SummaryFunctions.Contains(s.Function) || (s.Function is "sum" or "avg" && !f.Summarizable))
				throw Invalid("Choose a supported field and summary function.");
		if (d.Summaries.Select(x => x.Function + "_" + x.Field).Distinct().Count() != d.Summaries.Count)
			throw Invalid("Remove duplicate summaries.");
	}

	private static void ValidateSorts(HrReportDesignDto d, Dictionary<string, HrReportFieldDto> fields)
	{
		var generated = d.Summaries.Select(x => x.Function + "_" + x.Field).Append("rowCount").ToHashSet();
		if (d.Sorts.Count > 4 || d.Sorts.Any(x => (!fields.ContainsKey(x.Field) && !generated.Contains(x.Field)) || x.Direction is not ("asc" or "desc")))
			throw Invalid("Choose up to four supported sort fields.");
		if (d.Layout == "summary" && d.Sorts.Any(x => !d.Groups.Contains(x.Field) && !generated.Contains(x.Field)))
			throw Invalid("Sort grouped summaries by a grouping field or a summary column.");
	}

	private static void ValidateParameters(HrReportDesignDto d, HrReportDatasetDto dataset)
	{
		// Existing saved salary definitions may still declare this retired option. Remove only one
		// exact legacy declaration; actual IncludeDrafts=true run requests remain rejected below.
		if (PayrollIssuedReportBoundary.IsSalaryDocument(d.DataSource) && d.Parameters.Count(x => x == "includeDrafts") == 1)
			d.Parameters.Remove("includeDrafts");
		if (d.Parameters.Distinct().Count() != d.Parameters.Count || d.Parameters.Any(x => !dataset.Parameters.Contains(x)))
			throw Invalid("A run parameter is not supported by this dataset.");
		if (d.DataSource is "attendance" or "leave" or "payroll_register" or "payroll_statement" && !d.Parameters.Contains("period"))
			throw Invalid("This dataset requires a reporting period parameter.");
		if (d.DataSource == "payroll_statement" && !d.Parameters.Contains("employeeIds"))
			throw Invalid("Salary statements require a staff parameter.");
		if (d.DataSource == "leave_balances" && !d.Parameters.Contains("academicYearId"))
			throw Invalid("Current leave balances require an academic year parameter.");
	}

	private static void ValidateLayout(HrReportDesignDto d, Dictionary<string, HrReportFieldDto> fields)
	{
		if ((d.Layout == "attendanceMatrix" || d.DataSource is "payroll_register" or "payroll_statement") && d.DefaultPeriod is not ("thisMonth" or "lastMonth"))
			throw Invalid("Choose This month or Last month as the default for a monthly report.");
		if (d.Layout == "attendanceMatrix" && d.Columns.Any(x => x.Field is not ("employeeCode" or "employeeName" or "department" or "employeeId")))
			throw Invalid("Monthly registers support staff identifier columns. Day columns are added automatically.");
		if (d.Layout is "attendanceMatrix" or "salaryComponents" && !d.Columns.Any(x => x.Field is "employeeCode" or "employeeName"))
			throw Invalid("Keep a staff code or name column in this register.");
		if (!string.IsNullOrEmpty(d.DateField) && (!fields.TryGetValue(d.DateField, out var date) || date.Type != "date"))
			throw Invalid("Choose a valid date basis.");
		if (d.DataSource != "employee" && !string.IsNullOrEmpty(d.DateField)) throw Invalid("This dataset uses its canonical reporting dates. Remove the custom date basis.");
		if (d.DataSource == "employee" && d.Parameters.Contains("period") && string.IsNullOrEmpty(d.DateField))
			throw Invalid("Choose a staff date basis or remove the reporting period parameter.");
		if (d.PaperSize is not ("A4" or "A3") || d.Orientation is not ("portrait" or "landscape"))
			throw Invalid("Choose A4/A3 and portrait/landscape.");
	}

	private static void ValidateChart(HrReportDesignDto d, Dictionary<string, HrReportFieldDto> fields)
	{
		if (d.Chart is { Type: not "none" } c)
		{
			if (c.Type is not ("kpi" or "bar" or "line" or "donut") || c.Function is not ("count" or "distinct" or "sum" or "avg"))
				throw Invalid("Choose a supported chart and aggregation.");
			if (c.Type != "kpi" && (c.CategoryField == null || !fields.ContainsKey(c.CategoryField)))
				throw Invalid("Select the chart category.");
			if (c.Function != "count" && (c.ValueField == null || !fields.TryGetValue(c.ValueField, out var f) || (c.Function is "sum" or "avg" && !f.Summarizable)))
				throw Invalid("Select a valid chart value.");
		}
	}

	private static void ValidateGroup(HrReportConditionGroupDto group, Dictionary<string, HrReportFieldDto> fields, int depth)
	{
		if (group == null || group.Conditions == null || group.Groups == null || group.Conditions.Any(x => x == null || string.IsNullOrWhiteSpace(x.Field)))
			throw Invalid("Provide complete filter groups and conditions.");
		if (depth > 1 || group.Match is not ("all" or "any") || group.Conditions.Count + group.Groups.Count > 20)
			throw Invalid("Use match all/any with at most one nested level and 20 conditions per group.");
		foreach (var c in group.Conditions)
		{
			if (!fields.TryGetValue(c.Field, out var f) || !f.Operators.Contains(c.Operator))
				throw Invalid("A filter field or operator is unsupported.");
			if (c.Operator is "empty" or "notEmpty") { if (c.AskWhenGenerating) throw Invalid("Empty/not-empty rules do not need a generation parameter."); continue; }
			var values = c.Operator is "in" or "notIn" or "between" ? c.Values ?? [] : [c.Value ?? ""];
			if (values.Count > 500 || values.Any(x => x?.Length > 2048)) throw Invalid("Use up to 500 filter values, each no longer than 2,048 characters.");
			if (c.AskWhenGenerating && (values.Count == 0 || values.All(string.IsNullOrWhiteSpace))) continue;
			if (values.Count == 0 || (c.Operator == "between" && values.Count != 2) || values.Any(string.IsNullOrWhiteSpace))
				throw Invalid("Enter all required filter values.");
			foreach (var value in values) _ = Parse(value, f.Type, strict: true);
		}
		foreach (var child in group.Groups) ValidateGroup(child, fields, depth + 1);
	}
	public static HrReportParametersDto ResolveParameters(HrReportDesignDto d, HrReportParametersDto p, DateTimeOffset now, string timezone)
	{
		Validate(d);
		if (p == null || p.EmployeeIds == null || p.Departments == null || p.FilterValues == null || p.Departments.Any(x => x == null))
			throw Invalid("Provide valid report parameters.");
		_ = ResolveFilters(d, p);
		p.TimeZone = timezone;
		p.EmployeeIds = p.EmployeeIds.Distinct().ToList();
		p.Departments = p.Departments.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
		if (p.EmployeeGroup.HasValue && !Enum.IsDefined(typeof(ShikshaMitra.Common.EmployeeGroupType), p.EmployeeGroup.Value))
			throw Invalid("Choose a supported staff group.");
		var supported = d.Parameters.ToHashSet();
		if ((!supported.Contains("employeeIds") && p.EmployeeIds.Count > 0) || (!supported.Contains("departments") && p.Departments.Count > 0)
			|| (!supported.Contains("includeDrafts") && p.IncludeDrafts) || (!supported.Contains("academicYearId") && p.AcademicYearId.HasValue)
			|| (!supported.Contains("educationMediumStageId") && p.EducationMediumStageId.HasValue) || (!supported.Contains("cycleId") && p.CycleId.HasValue)
			|| (!supported.Contains("employeeGroup") && p.EmployeeGroup.HasValue)) throw Invalid("The template does not expose this run parameter.");
		if (p.EmployeeIds.Count > 1000 || p.Departments.Count > 100 || p.Departments.Any(x => x.Length > 128))
			throw Invalid("Narrow the staff selection.");
		if (d.DataSource == "leave_balances" && !p.AcademicYearId.HasValue) throw Invalid("Choose the academic year for current leave balances.");
		if (!supported.Contains("period")) { p.FromDate = null; p.ToDate = null; p.Month = null; return p; }
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(timezone)).Date);
		var first = new DateOnly(today.Year, today.Month, 1);
		p.Period = string.IsNullOrWhiteSpace(p.Period) ? d.DefaultPeriod : p.Period;
		(p.FromDate, p.ToDate) = p.Period switch
		{
			"today" => (today, today),
			"yesterday" => (today.AddDays(-1), today.AddDays(-1)),
			"last7Days" => (today.AddDays(-6), today),
			"thisMonth" => (first, first.AddMonths(1).AddDays(-1)),
			"lastMonth" => (first.AddMonths(-1), first.AddDays(-1)),
			"date" when p.FromDate.HasValue => (p.FromDate.Value, p.FromDate.Value),
			"academicYear" when p.AcademicYearId.HasValue && p.FromDate.HasValue && p.ToDate.HasValue => (p.FromDate.Value, p.ToDate.Value),
			"month" when DateOnly.TryParseExact(p.Month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var selected) => (selected, selected.AddMonths(1).AddDays(-1)),
			"custom" when p.FromDate.HasValue && p.ToDate.HasValue => (p.FromDate.Value, p.ToDate.Value),
			_ => throw Invalid("Choose a period or enter both dates.")
		};
		if (p.FromDate > p.ToDate || p.FromDate.Value.Year < 1900 || p.ToDate.Value.Year > 2200)
			throw Invalid("Enter a valid reporting range.");
		if (d.DataSource != "payroll_statement" && p.ToDate.Value.DayNumber - p.FromDate.Value.DayNumber > 365)
			throw Invalid("Limit the reporting period to 366 days.");
		if ((d.Layout == "attendanceMatrix" || d.DataSource == "payroll_register") && (p.FromDate.Value.Year != p.ToDate.Value.Year || p.FromDate.Value.Month != p.ToDate.Value.Month))
			throw Invalid("Choose one month for this register.");
		if ((d.Layout == "attendanceMatrix" || d.DataSource == "payroll_register") && (p.FromDate.Value.Day != 1 || p.ToDate.Value.Day != DateTime.DaysInMonth(p.ToDate.Value.Year, p.ToDate.Value.Month)))
			throw Invalid("Choose a complete month for this register.");
		if (d.DataSource == "payroll_statement" && p.EmployeeIds.Count != 1) throw Invalid("Choose exactly one staff member for a salary statement.");
		if (d.DataSource == "payroll_statement")
		{
			p.FromDate = new DateOnly(p.FromDate.Value.Year, p.FromDate.Value.Month, 1);
			p.ToDate = new DateOnly(p.ToDate.Value.Year, p.ToDate.Value.Month, 1).AddMonths(1).AddDays(-1);
		}
		p.Month = p.FromDate.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture);
		return p;
	}
}
