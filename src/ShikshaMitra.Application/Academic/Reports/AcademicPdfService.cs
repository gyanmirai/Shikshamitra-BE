using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Common.PDF;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Academic.Reports;

/// <summary>
/// Generates styled PDF reports for curriculum report types.
/// Uses QuestPDF Fluent API directly for a rich, professional layout.
/// Header (navy banner + title) and footer (date left, page X of Y right) are shared across all report types.
/// </summary>
public class AcademicPdfService : ITransientDependency
{
	internal sealed record SummarySection(string Title, KeyValuePair<string, int>[] Counts, bool Inline = false);
	private sealed record TablePresentation(string Subtitle, IReadOnlyList<SummarySection> Summaries, SummarySection? Totals,
		IReadOnlyDictionary<string, decimal>? DecimalSummary = null, bool ShowFilters = false);
	private const string AccentColor = "#1E3A5F";
	private const string AccentLight = "#EEF2F7";
	private const string AltRowBg = "#F8FAFC";
	private const string BorderColor = "#CBD5E1";

	public static bool IsCurriculumReport(string reportType) =>
		reportType is AcademicReportTypes.ChapterProgressReport
			or AcademicReportTypes.SubjectWiseChapterCoverage
			or AcademicReportTypes.ChapterDescriptionSummary
			or AcademicReportTypes.TimelineReport
			or AcademicReportTypes.ClassWiseChapterAssignment
			or AcademicReportTypes.CurriculumCompletionReport
			or AcademicReportTypes.ChapterRevisionTracker;

	public async Task<byte[]> GenerateReportPdf(AcademicReportPreviewDto report)
	{
		return await Task.FromResult(CreateDocument(report).GeneratePdf());
	}

	public void WriteReportPdf(AcademicReportPreviewDto report, Stream destination)
	{
		CreateDocument(report).GeneratePdf(destination);
	}

	internal void WriteReportPdf(AcademicReportPreviewDto report, IEnumerable<Dictionary<string, string?>> rows,
		int rowCount, Stream destination) => CreateDocument(report, rows, rowCount).GeneratePdf(destination);

	internal byte[] GenerateTabularReportPdf(AcademicReportPreviewDto report, string subtitle,
		IReadOnlyList<SummarySection> summaries, SummarySection? totals = null) =>
		CreateDocument(report, presentation: new(subtitle, summaries, totals)).GeneratePdf();

	internal byte[] GenerateScopedTabularReportPdf(AcademicReportPreviewDto report, string subtitle,
		IReadOnlyDictionary<string, decimal> summary) =>
		CreateDocument(report, presentation: new(subtitle, [], null, summary, ShowFilters: true)).GeneratePdf();

	private static IDocument CreateDocument(AcademicReportPreviewDto report,
		IEnumerable<Dictionary<string, string?>>? rows = null, int? rowCount = null, TablePresentation? presentation = null)
	{
		return Document.Create(container =>
		{
			container.Page(page =>
			{
				page.Size(presentation != null && report.Columns.Count > 12 ? PageSizes.A3.Landscape() : PageSizes.A4.Landscape());
				page.Margin(20);
				page.DefaultTextStyle(x => x.FontSize(8.5f).FontColor(Colors.Grey.Darken4).WithPortableFonts());

				page.Header().Element(c => AcademicReportIdentityHeader.Compose(c, report,
					header => ComposeHeader(header, report, presentation?.Subtitle ?? "Curriculum Report")));
				page.Content().Element(c => ComposeContent(c, report, rows ?? report.Rows, rowCount ?? report.Rows.Count, presentation));
				page.Footer().Element(ComposeFooter);
			});
		});
	}

	private static void ComposeHeader(IContainer container, AcademicReportPreviewDto report, string subtitle)
	{
		container.Background(AccentColor).Padding(14).Row(row =>
		{
			row.RelativeItem().Column(left =>
			{
				left.Item().Text(report.ReportType)
					.FontSize(16).Bold().FontColor(Colors.White);
				left.Item().Text($"{subtitle} \u2022 School Management System")
					.FontSize(8).FontColor("#93C5FD");
			});
			row.ConstantItem(180).AlignRight().AlignMiddle().Column(right =>
			{
				var istTime = DateTime.UtcNow.AddMinutes(330);
				right.Item().AlignRight().Text($"Generated: {istTime:dd MMM yyyy, hh:mm tt} IST")
					.FontSize(7.5f).FontColor("#BFDBFE");
				right.Item().AlignRight().Text($"Records: {report.TotalCount}")
					.FontSize(7.5f).FontColor("#BFDBFE");
			});
		});
	}

	private static void ComposeContent(IContainer container, AcademicReportPreviewDto report,
		IEnumerable<Dictionary<string, string?>> rows, int rowCount, TablePresentation? presentation)
	{
		if (presentation == null)
		{
			ComposeTable(container, report, rows, rowCount);
			return;
		}

		container.Column(column =>
		{
			if (presentation.ShowFilters && !string.IsNullOrWhiteSpace(report.FilterSummary))
				column.Item().PaddingBottom(8).Text(report.FilterSummary).FontSize(8).FontColor(AccentColor);
			column.Item().Element(table => ComposeTable(table, report, rows, rowCount, compact: true, presentation.Totals));
			foreach (var summary in presentation.Summaries)
			{
				if (summary.Counts.Length == 0) continue;
				var sectionContainer = column.Item().ShowEntire().PaddingTop(8);
				if (summary.Inline)
				{
					ComposeInlineSummary(sectionContainer, summary);
					continue;
				}
				sectionContainer.Column(section =>
				{
					section.Spacing(3);
					section.Item().Text(summary.Title).FontSize(10).Bold().FontColor(AccentColor);
					section.Item().Table(metrics =>
					{
						metrics.ColumnsDefinition(columns =>
						{
							columns.RelativeColumn();
							columns.RelativeColumn();
							columns.RelativeColumn();
						});
						foreach (var count in summary.Counts)
							metrics.Cell().PaddingRight(6).Text($"{count.Key}: {count.Value}");
					});
				});
			}
			if (presentation.DecimalSummary is { Count: > 0 } figures)
			{
				column.Item().PaddingTop(8).Text("Summary").Bold().FontColor(AccentColor);
				column.Item().Table(metrics =>
				{
					metrics.ColumnsDefinition(columns =>
					{
						columns.RelativeColumn();
						columns.RelativeColumn();
					});
					foreach (var figure in figures)
					{
						metrics.Cell().Padding(3).Text(figure.Key);
						metrics.Cell().Padding(3).AlignRight().Text(figure.Value.ToString("#,##0.##", System.Globalization.CultureInfo.InvariantCulture));
					}
				});
			}
		});
	}

	private static void ComposeInlineSummary(IContainer container, SummarySection summary)
	{
		container.Background(AccentLight).Border(0.5f).BorderColor(BorderColor).Padding(8).Row(row =>
		{
			row.ConstantItem(88).Text(summary.Title).Bold().FontColor(AccentColor);
			foreach (var count in summary.Counts)
			{
				row.RelativeItem().PaddingRight(6).Text(text =>
				{
					text.Span(count.Key + ": ");
					text.Span(count.Value.ToString("N0")).Bold().FontColor(AccentColor);
				});
			}
		});
	}

	private static void ComposeTable(IContainer container, AcademicReportPreviewDto report,
		IEnumerable<Dictionary<string, string?>> rows, int rowCount, bool compact = false, SummarySection? totals = null)
	{
		if (rowCount == 0 && totals == null)
		{
			container.Background(AccentLight).Padding(20).AlignCenter()
				.Text("No records found for the selected filters.")
				.FontSize(10).FontColor(Colors.Grey.Medium);
			return;
		}

		container.Table(table =>
		{
			table.ColumnsDefinition(cols =>
			{
				foreach (var _ in report.Columns)
					cols.RelativeColumn();
			});

			table.Header(header =>
			{
				foreach (var col in report.Columns)
				{
					header.Cell()
						.Background(AccentColor)
						.BorderBottom(1.5f).BorderColor(AccentColor)
						.PaddingHorizontal(compact ? 4 : 8).PaddingVertical(7)
						.Text(col.Label)
						.FontSize(compact ? 7.5f : 8).BreakAnywhere(compact).Bold().FontColor(Colors.White);
				}
			});

			if (rowCount == 0)
			{
				table.Cell().ColumnSpan((uint)report.Columns.Count).Padding(10).AlignCenter()
					.Text("No records found for the selected filters.");
			}

			var rowIndex = 0;
			foreach (var row in rows)
			{
				var bg = rowIndex % 2 == 1 ? AltRowBg : "#FFFFFF";
				foreach (var col in report.Columns)
				{
					var value = row.TryGetValue(col.Id, out var v) ? v ?? string.Empty : string.Empty;

					if (!compact && !string.IsNullOrEmpty(value))
					{
						if (value.Contains("<") && value.Contains(">"))
						{
							value = Regex.Replace(value, "<[^>]*>", string.Empty);
						}
						if (value.Contains("&"))
						{
							value = WebUtility.HtmlDecode(value);
						}
					}

					var cell = table.Cell()
						.Background(bg)
						.BorderBottom(0.5f).BorderColor(BorderColor)
						.PaddingHorizontal(compact ? 4 : 8).PaddingVertical(5);
					if (col.Numeric) cell = cell.AlignRight();
					cell.Text(value)
						.FontSize(compact ? 7.5f : 8).BreakAnywhere(compact).FontColor(Colors.Grey.Darken4);
				}
				rowIndex++;
			}

			if (totals is { Counts.Length: > 0 })
			{
				var counts = totals.Counts.ToDictionary(count => count.Key, count => count.Value, StringComparer.Ordinal);
				var labelColumns = report.Columns.TakeWhile(column => !counts.ContainsKey(column.Id)).Count();
				TotalCell(table.Cell().ColumnSpan((uint)Math.Max(1, labelColumns)))
					.Text(totals.Title).Bold().FontColor(AccentColor);
				foreach (var column in report.Columns.Skip(Math.Max(1, labelColumns)))
				{
					TotalCell(table.Cell()).Text(counts.TryGetValue(column.Id, out var value) ? value.ToString("N0") : string.Empty)
						.Bold().FontColor(AccentColor);
				}
			}
		});
	}

	private static IContainer TotalCell(IContainer cell) =>
		cell.Background(AccentLight).BorderTop(1).BorderColor(AccentColor).PaddingHorizontal(4).PaddingVertical(7);

	private static void ComposeFooter(IContainer container)
	{
		container.Row(row =>
		{
			var istTime = DateTime.UtcNow.AddMinutes(330);
			row.RelativeItem().AlignLeft().Text($"Date: {istTime:dd MMM yyyy}")
				.FontSize(7).FontColor(Colors.Grey.Medium);
			row.RelativeItem().AlignRight().Text(text =>
			{
				text.Span("Page ").FontSize(7).FontColor(Colors.Grey.Medium);
				text.CurrentPageNumber().FontSize(7).FontColor(Colors.Grey.Medium);
				text.Span(" of ").FontSize(7).FontColor(Colors.Grey.Medium);
				text.TotalPages().FontSize(7).FontColor(Colors.Grey.Medium);
			});
		});
	}
}
