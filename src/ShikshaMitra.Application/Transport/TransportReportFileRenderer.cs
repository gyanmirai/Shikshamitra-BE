using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Reports;
using ShikshaMitra.Common;
using ShikshaMitra.Common.Excel;
using ShikshaMitra.Common.Excel.Elements;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
public class TransportReportFileRenderer(AcademicReportIdentityService identity, AcademicPdfService pdf,
	IExcelService excel, TransportReportOptionsReader options) : ApplicationService, ITransientDependency
{
	internal async Task<byte[]> RenderAsync(TransportReportRequestDto request, TransportReportPreviewDto data)
	{
		var definition = TransportReportCriteria.Resolve(request.ReportType).Display;
		var context = await options.GetAsync(request.AcademicYearId, request.AcademicMediumId);
		var filters = Describe(request, context);
		var scope = context.AcademicYearName ?? string.Empty;
		var displayRows = ReportDateTimeDisplay.FormatRows(data.Rows, data.Columns.Select(column => (column.Key, column.Label)));
		if (request.Format == "pdf")
		{
			var report = new AcademicReportPreviewDto
			{
				ReportType = definition.Name, GeneratedAtUtc = DateTime.UtcNow,
				FilterSummary = string.Join(" · ", new[] { scope }.Concat(filters.Select(pair => $"{pair.Key}: {pair.Value}"))),
				TotalCount = data.TotalCount, Rows = displayRows,
				Columns = data.Columns.Select(column => new AcademicReportColumnDto { Id = column.Key, Label = column.Label, Numeric = column.Numeric }).ToList(),
				NormalizedFilters = new() { AcademicYearId = request.AcademicYearId }
			};
			await identity.PrepareAsync(report);
			return pdf.GenerateScopedTabularReportPdf(report, "Transport Report", data.Summary);
		}
		var reportRows = new List<ExcelRow> { Row(data.Columns.Select(column => (object)column.Label).ToArray()) };
		reportRows.AddRange(displayRows.Select(row => Row(data.Columns.Select(column => CellValue(column, row.GetValueOrDefault(column.Key))).ToArray())));
		var details = new List<ExcelRow>
		{
			Row("Report", definition.Name), Row("School", CurrentTenant.Name ?? string.Empty), Row("Academic context", scope),
			Row("Generated (UTC)", DateTime.UtcNow.ToString("dd-MM-yyyy h:mm tt", CultureInfo.InvariantCulture)), Row("Records", data.TotalCount)
		};
		details.AddRange(filters.Select(pair => Row(pair.Key, pair.Value)));
		details.AddRange(data.Summary.Select(pair => Row(pair.Key, pair.Value)));
		return excel.GenerateExcelAsBytes(new ExcelDocument
		{
			OutputFileName = "Transport Report.xlsx",
			Sheets = [new ExcelSheet { SheetName = "Report", Rows = reportRows }, new ExcelSheet { SheetName = "Report details", Rows = details }]
		});
	}

	private static object CellValue(TransportReportColumnDto column, string? value) => column.Numeric &&
		decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ? amount : ReportPlainText.Convert(value);

	private static ExcelRow Row(params object[] values) => new() { Cells = values.Select(value => new ExcelCell { Value = value }).ToList() };

	private static List<KeyValuePair<string, string>> Describe(TransportReportRequestDto input, TransportReportOptionsDto options)
	{
		var result = new List<KeyValuePair<string, string>>();
		var definition = options.ReportTypes.First(item => item.Id == input.ReportType);
		void Add(string label, string? value)
		{
			if (!string.IsNullOrWhiteSpace(value)) result.Add(new(label, value));
		}
		void Lookup(string label, string key, string? value)
		{
			if (value == null) return;
			Add(label, options.Options.GetValueOrDefault(key)?.FirstOrDefault(item => item.Id == value)?.Name ?? "Selected record");
		}
		Lookup("Route", "routeId", input.RouteId?.ToString());
		Lookup("Stop", "stopId", input.StopId?.ToString());
		Lookup("Vehicle", "vehicleId", input.VehicleId?.ToString());
		Lookup("Staff", "staffId", input.StaffId?.ToString());
		Lookup("Class", "standardId", input.StandardId?.ToString());
		Lookup("Division", "divisionId", input.DivisionId?.ToString());
		Lookup("Zone", "zoneId", input.ZoneId);
		Add("Service", input.Direction);
		Add("Status", input.Status);
		Add("Document", definition.DocumentTypes?.FirstOrDefault(item => item.Id == input.DocumentType)?.Name);
		Add("From", input.From?.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture));
		Add("To", input.To?.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture));
		Add("As of", input.AsOf?.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture));
		Add("Expiry window", input.ExpiryDays.HasValue ? $"{input.ExpiryDays} days" : null);
		return result;
	}
}
