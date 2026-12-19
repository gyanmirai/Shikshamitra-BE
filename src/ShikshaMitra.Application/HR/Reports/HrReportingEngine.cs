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
	internal const int StoredPageSize = 200;
	public const int MaximumPopulation = 500000;
	public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
	internal static IEnumerable<HrReportRunPage> CreatePages(HrReportRun run, HrReportingResult result) =>
		result.Rows.Chunk(StoredPageSize).Select((rows, index) =>
			new HrReportRunPage(Guid.NewGuid(), run.TenantId, run.Id, index, JsonSerializer.Serialize(rows, Json), run.ExpiresAt));

	internal static List<Dictionary<string, object?>> ReadPage(HrReportRunPage page) =>
		JsonSerializer.Deserialize<List<Dictionary<string, object?>>>(page.RowsJson, Json)!;

	public static BusinessException Invalid(string message) => new BusinessException(HRErrorCodes.ReportDesignInvalid).WithData("errors", message);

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
