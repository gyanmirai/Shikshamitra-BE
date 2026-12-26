using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Common.PDF;
using ShikshaMitra.Common;

namespace ShikshaMitra.HR.Reports;

public static class HrReportingDocumentWriter
{
	public static Task<long> ExcelAsync(HrReportRun run, HrReportingResult result, Func<ReadOnlyMemory<byte>, Task> write,
		IAsyncEnumerable<List<Dictionary<string, object?>>>? pages = null)
	{
		var parameters = JsonSerializer.Deserialize<HrReportParametersDto>(run.ParametersJson, HrReportingEngine.Json)!;
		var context = Context(run);
		string[] details = [result.SchoolName, result.SchoolAddress, run.Name, context, "Template: " + run.TemplateId + " revision " + run.Revision,
			"Rules: " + Rules(run), "Parameters: " + run.ParametersJson, "Rows: " + run.RowCount];
		return HrReportingWorkbook.WriteAsync(write, result, run.Name, context, parameters.TimeZone,
			run.DataSource == "table:payroll-review-sheet", details.Concat(result.Warnings), pages);
	}

	internal static void EnsurePdfSize(int rows, int columns)
	{
		if (rows > 10000 || (long)rows * columns > 200000)
			throw HrReportingEngine.Invalid("PDF supports up to 10,000 rows and 200,000 cells. Use Excel or narrow the report.");
	}

	public static byte[] Pdf(HrReportRun run, HrReportingResult result)
	{
		EnsurePdfSize(result.Rows.Count, result.Columns.Count);
		QuestPDF.Settings.License = LicenseType.Community;
		var design = JsonSerializer.Deserialize<HrReportDesignDto>(run.DefinitionJson, HrReportingEngine.Json)!;
		var parameters = JsonSerializer.Deserialize<HrReportParametersDto>(run.ParametersJson, HrReportingEngine.Json)!;
		var firstColumns = result.Columns.Take(2).ToList();
		var sections = result.Columns.Count <= 8 ? new List<List<HrReportFieldDto>> { result.Columns }
			: result.Columns.Skip(2).Chunk(6).Select(chunk => firstColumns.Concat(chunk).ToList()).ToList();
		return Document.Create(document =>
		{
			foreach (var fields in sections)
			{
				document.Page(page =>
				{
					var size = design.PaperSize == "A3" ? PageSizes.A3 : PageSizes.A4;
					page.Size(design.Orientation == "portrait" ? size.Portrait() : size.Landscape()); page.Margin(24);
					page.DefaultTextStyle(s => s.WithPortableFonts().FontSize(8));
					page.Header().PaddingBottom(12).Column(column =>
					{
						column.Item().Text(result.SchoolName).FontSize(14).SemiBold();
						if (!string.IsNullOrEmpty(result.SchoolAddress)) column.Item().Text(result.SchoolAddress);
						column.Item().Text(run.Name).FontSize(12).SemiBold();
						column.Item().Text(Context(run));
						if (design.DataSource != HrReportDataSources.PayrollRegister || run.DataSource != "table:hr-salary-documents")
							column.Item().Text("Staff selection: " + (parameters.EmployeeIds.Count > 0 ? parameters.EmployeeIds.Count + " selected staff" : "All authorized staff") + "; departments: " + (parameters.Departments.Count > 0 ? string.Join(", ", parameters.Departments) : "All"));
						column.Item().Text("Rules: " + Rules(run));
						if (run.DataSource == "table:hr-salary-documents" || PayrollIssuedReportBoundary.IsStatutory(design.DataSource))
							foreach (var warning in result.Warnings) column.Item().Text(warning);
						if (design.DataSource == HrReportDataSources.PayrollStatement || PayrollIssuedReportBoundary.IsMonthly(design.DataSource))
							column.Item().Text(PayrollIssuedReportBoundary.IsStatutory(design.DataSource)
								? "Issued payroll only. Blank amounts are not known and are left out of totals."
								: "Issued payroll only. Unavailable months are not counted as zero pay.");
					});
					page.Content().Table(table =>
					{
						table.ColumnsDefinition(columns => { foreach (var _ in fields) columns.RelativeColumn(); });
						table.Header(header => { foreach (var f in fields) header.Cell().Background(Colors.Grey.Lighten3).Padding(5).Text(f.Label).SemiBold(); });
						foreach (var row in result.Rows)
							foreach (var f in fields) table.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(4).Text(Display(row.GetValueOrDefault(f.Id), f.Type, parameters.TimeZone));
						if (result.Rows.Count == 0) foreach (var _ in fields) table.Cell().Padding(6).Text("No matching records");
						if (fields.Any(f => result.Totals.TryGetValue(f.Id, out var total) && total.HasValue))
							foreach (var f in fields) table.Cell().Padding(5).Text(result.Totals.TryGetValue(f.Id, out var n) && n.HasValue
								? n.Value.ToString(f.Type == "money" ? "N2" : "0.##", CultureInfo.InvariantCulture)
								: f == fields[0] ? "Totals" : "").SemiBold();
					});
					page.Footer().AlignRight().Text(text => { text.Span("Page "); text.CurrentPageNumber(); text.Span(" of "); text.TotalPages(); });
				});
			}
		}).GeneratePdf();
	}
	private static string Context(HrReportRun run)
	{
		var p = JsonSerializer.Deserialize<HrReportParametersDto>(run.ParametersJson, HrReportingEngine.Json)!;
		var period = p.FromDate.HasValue ? $"{p.FromDate:dd MMM yyyy} to {p.ToDate:dd MMM yyyy}" : "Current records";
		var context = $"Period: {period} | Captured: {TimeZoneInfo.ConvertTime(run.CapturedAt, TimeZoneInfo.FindSystemTimeZoneById(p.TimeZone)):dd MMM yyyy HH:mm} {p.TimeZone} | {run.RowCount} rows";
		return run.DataSource == "table:hr-salary-documents" ? $"{context} | Export reference: {run.Id}" : context;
	}
	private static string Rules(HrReportRun run)
	{
		if (run.DataSource.StartsWith("table:", StringComparison.Ordinal)) return run.ExtraProperties.GetValueOrDefault("tableExportContext")?.ToString() ?? "Complete table matching the captured screen filters and authorized staff scope";
		var design = JsonSerializer.Deserialize<HrReportDesignDto>(run.DefinitionJson, HrReportingEngine.Json)!;
		var p = JsonSerializer.Deserialize<HrReportParametersDto>(run.ParametersJson, HrReportingEngine.Json)!;
		var fields = HrReportingCatalogue.Datasets().Single(x => x.Id == design.DataSource).Fields.ToDictionary(x => x.Id, x => x.Label);
		string Group(HrReportConditionGroupDto g, string path)
		{
			var conditions = g.Conditions.Select((c, i) =>
			{
				var supplied = c.AskWhenGenerating ? p.FilterValues.GetValueOrDefault(path + "." + i) : null;
				var value = supplied?.Value ?? c.Value; var values = supplied?.Values ?? c.Values;
				var comparison = c.Operator switch { "equals" => "is", "notEquals" => "is not", "gte" => "at least", "lte" => "at most", "gt" => "greater than", "lt" => "less than", "in" => "in", "notIn" => "not in", "empty" => "is empty", "notEmpty" => "is not empty", _ => c.Operator };
				return fields.GetValueOrDefault(c.Field, c.Field) + " " + comparison + " " + (values?.Count > 0 ? string.Join(", ", values) : value ?? "");
			}).Concat(g.Groups.Select((child, i) => "(" + Group(child, path + ".g" + i) + ")"));
			return string.Join(g.Match == "any" ? " OR " : " AND ", conditions);
		}
		var rules = Group(design.Filters, "filters"); return string.IsNullOrEmpty(rules) ? "No additional template filters" : rules;
	}
	internal static string? Scalar(object? value) => value is JsonElement element ? element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : element.ToString() : Convert.ToString(value, CultureInfo.InvariantCulture);
	private static string Display(object? value, string type, string timezone)
	{
		var text = Scalar(value); if (text == null) return "Unavailable";
		if (type == "money" && decimal.TryParse(text, CultureInfo.InvariantCulture, out var money)) return money.ToString("N2", CultureInfo.InvariantCulture);
		if (type == "date" && DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
		if (type == "datetime" && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp)) return TimeZoneInfo.ConvertTime(timestamp, TimeZoneInfo.FindSystemTimeZoneById(timezone)).ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);
		return ReportPlainText.Convert(text);
	}
}
