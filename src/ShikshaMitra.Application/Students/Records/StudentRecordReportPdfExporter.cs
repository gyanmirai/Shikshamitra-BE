using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Academic.Reports;
using ShikshaMitra.Common;
using ShikshaMitra.Common.PDF;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Records;

public class StudentRecordReportPdfExporter(AcademicReportIdentityService identity, AcademicPdfService renderer) : ITransientDependency
{
	internal async Task<byte[]> GenerateAsync(string reportType, List<string> columns, List<Dictionary<string, string?>> rows,
		long? grandTotal, DateOnly? ageAsOf, AcademicReportPreviewDto? branding, Dictionary<string, int>? summary = null)
	{
		QuestPDF.Settings.License = LicenseType.Community;
		return reportType switch
		{
			StudentOperationalReportTypes.AddressLabels when !rows.Any(row => row.GetValueOrDefault("Address Source") == "Missing Address") => AddressLabels(rows),
			StudentOperationalReportTypes.DetailForm => DetailForm(rows, branding ?? throw new BusinessException("Students:Records:InvalidReport")),
			_ => await GenerateTableAsync(reportType, columns, rows, grandTotal, ageAsOf, summary)
		};
	}

	private async Task<byte[]> GenerateTableAsync(string reportType, List<string> columns, List<Dictionary<string, string?>> rows,
		long? grandTotal, DateOnly? ageAsOf, Dictionary<string, int>? summary)
	{
		var title = StudentRecordReportAppService.ReportTitle(reportType);
		if (StudentDemographicReportQueryService.IsDemographicDistribution(reportType) && columns.Contains("Division"))
			title += " (Class & Division)";
		var report = new AcademicReportPreviewDto
		{
			ReportType = ageAsOf is DateOnly date ? $"{title} (as of {date.ToString(summary != null ? "dd-MM-yyyy" : "yyyy-MM-dd", CultureInfo.InvariantCulture)})" : title,
			TotalCount = rows.Count,
			Columns = columns.Select(column => new AcademicReportColumnDto { Id = column, Label = column }).ToList(),
			Rows = grandTotal is long total ? [.. rows, StudentSummaryReportDisplay.TotalsRow(columns, total, summary)] : rows
		};
		await identity.PrepareAsync(report);
		var sections = summary?.Chunk(24).Select((counts, index) =>
			new AcademicPdfService.SummarySection(index == 0 ? "Summary" : "Summary (continued)", counts)).ToArray() ?? [];
		return renderer.GenerateTabularReportPdf(report, "Student Records Report", sections);
	}

	internal async Task<AcademicReportPreviewDto> PrepareDetailBrandingAsync(StudentRecordReportInput input, StudentRecordReportSubject subject)
	{
		var branding = new AcademicReportPreviewDto
		{
			NormalizedFilters = new()
			{
				AcademicYearId = input.AcademicYearId,
				ClassIds = subject.StandardId is { } standard ? [standard] : null,
				DivisionIds = subject.DivisionId is { } division ? [division] : null
			}
		};
		await identity.PrepareAsync(branding, input.BoardId, input.MediumId);
		return branding;
	}

	private static byte[] AddressLabels(List<Dictionary<string, string?>> rows) => Document.Create(document =>
		document.Page(page =>
		{
			page.Size(PageSizes.A4);
			page.Margin(28);
			page.DefaultTextStyle(style => style.WithPortableFonts().FontSize(10));
			page.Content().Table(table =>
			{
				table.ColumnsDefinition(columns => { columns.RelativeColumn(); columns.RelativeColumn(); });
				foreach (var row in rows)
					table.Cell().ShowEntire().Padding(4).Border(0.5f).BorderColor(Colors.Grey.Lighten1).MinHeight(64).Padding(9).Column(label =>
					{
						label.Spacing(3);
						label.Item().Text(row["Student"] ?? string.Empty).SemiBold();
						label.Item().Text(row["Address"] ?? string.Empty);
						if (row.TryGetValue("Address Source", out var source))
							label.Item().Text(source ?? string.Empty).FontSize(8);
					});
			});
		})).GeneratePdf();

	private static byte[] DetailForm(List<Dictionary<string, string?>> rows, AcademicReportPreviewDto branding) => Document.Create(document =>
		document.Page(page =>
		{
			page.Size(PageSizes.A4);
			page.Margin(36);
			page.DefaultTextStyle(style => style.WithPortableFonts().FontSize(10));
			page.Header().Column(header =>
			{
				header.Spacing(5);
				if (branding.IdentityBanner != null)
					header.Item().MaxHeight(80).Image(branding.IdentityBanner).FitArea();
				else if (branding.IdentityLogo != null)
					header.Item().Width(48).Height(48).Image(branding.IdentityLogo).FitArea();
				if (!string.IsNullOrWhiteSpace(branding.IdentitySchoolName))
					header.Item().Text(branding.IdentitySchoolName).SemiBold();
				header.Item().Text("Student Information").FontSize(17).Bold();
				header.Item().LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten1);
			});
			page.Content().PaddingTop(9).Column(content =>
			{
				content.Spacing(12);
				foreach (var section in rows.GroupBy(row => row["Section"]))
					content.Item().Table(table =>
					{
						table.ColumnsDefinition(columns => { columns.ConstantColumn(138); columns.RelativeColumn(); });
						table.Header(header => header.Cell().ColumnSpan(2).Background(Colors.Grey.Lighten3)
							.Padding(6).Text(section.Key ?? string.Empty).SemiBold());
						foreach (var row in section)
						{
							table.Cell().PaddingVertical(4).PaddingHorizontal(6).Text(row["Field"] ?? string.Empty).SemiBold();
							table.Cell().PaddingVertical(4).PaddingHorizontal(6).Text(ReportPlainText.Convert(row["Value"] ?? "—"));
						}
					});
			});
			page.Footer().AlignRight().Text(text =>
			{
				text.Span("Page ");
				text.CurrentPageNumber();
			});
		})).GeneratePdf();
}
