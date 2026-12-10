using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Common.PDF;

namespace ShikshaMitra.Finance.Reports;

public class FinancePdfService : ITransientDependency
{
	public Task<byte[]> GenerateReportPdfAsync(FinanceReportPreviewDto data, FinanceReportBranding? branding = null,
		FinanceReportPdfScope? scope = null)
	{
		QuestPDF.Settings.License = LicenseType.Community;
		PortablePdfFonts.EnsureRegistered();
		var generatedAt = DateTimeOffset.UtcNow.ToOffset(FinancePhaseOneReportRows.SchoolOffset);

		var document = Document.Create(container =>
		{
			container.Page(page =>
			{
				page.Size((data.Columns.Count > 11 ? PageSizes.A3 : PageSizes.A4).Landscape());
				page.Margin(1, Unit.Centimetre);
				page.PageColor(Colors.White);
				page.DefaultTextStyle(x => x.FontSize(data.Columns.Count > 11 ? 8 : 10)
					.FontFamily(PortablePdfFonts.DefaultFamily, PortablePdfFonts.GujaratiFamily));

				page.Header().Element(header => FinanceReportPdfHeader.Compose(header, branding, data.ReportType,
					generatedAt, FinanceReportPdfMetadata.HeaderLine(data, scope), FinanceReportPdfMetadata.Filters(data, scope)));
				page.Content().PaddingTop(8).PaddingBottom(6).Element(content =>
				{
					if (data.Outstanding is { } outstanding)
						FinanceOutstandingPdfTable.Compose(content, data, outstanding);
					else
						ComposeStandardReport(content, data);
				});

				page.Footer().AlignCenter().Text(x =>
				{
					x.Span("Page ");
					x.CurrentPageNumber();
					x.Span(" of ");
					x.TotalPages();
				});
			});
		});

		return Task.FromResult(document.GeneratePdf());
	}

	private static void ComposeStandardReport(IContainer content, FinanceReportPreviewDto data)
	{
		if (data.Rows.Count == 0 || data.Columns.Count == 0)
		{
			content.PaddingTop(14).Text("No data found for the selected filters.");
			return;
		}
		if (data.Grouping is { Groups.Count: > 0 } grouped)
			content.Column(column => ComposeGroupSections(column, data, grouped.Groups, 0));
		else
			ComposeTable(content, data, 0, data.Rows.Count);
	}

	private static void ComposeGroupSections(ColumnDescriptor column, FinanceReportPreviewDto data,
		IReadOnlyList<FinanceReportGroupDto> groups, int depth)
	{
		foreach (var group in groups)
			column.Item().PaddingTop(3).Decoration(decoration =>
			{
				FinanceReportPdfTableStyle.GroupHeading(decoration.Before(), group.Label, depth);
				if (group.Children.Count == 0)
					ComposeTable(decoration.Content(), data, group.StartRow, group.RowCount);
				else
					decoration.Content().Column(children => ComposeGroupSections(children, data, group.Children, depth + 1));
			});
	}

	private static void ComposeTable(IContainer content, FinanceReportPreviewDto data, int start, int count)
	{
		content.Table(table =>
		{
			FinanceReportPdfTableStyle.DefineColumns(table, data.Columns);
			FinanceReportPdfTableStyle.ColumnHeadings(table, data.Columns);
			for (var index = start; index < start + count; index++)
				FinanceReportPdfTableStyle.DetailRow(table, data.Columns, data.Rows[index]);
		});
	}
}
