using System;
using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Common.PDF;

namespace ShikshaMitra.Academic.Examination.Results;

internal static class ReportCardPilotPdfRenderer
{
	internal static byte[] Render(ReportCardPilotCardDto card, DateTime? publishedAt)
	{
		QuestPDF.Settings.License = LicenseType.Community;
		var title = publishedAt.HasValue ? "Report card" : "Demo report card";
		return Document.Create(document => document.Page(page =>
		{
			page.Size(PageSizes.A4);
			page.Margin(36);
			page.DefaultTextStyle(style => style.WithPortableFonts().FontSize(10));
			page.Header().PaddingBottom(16).Column(header =>
			{
				header.Spacing(4);
				header.Item().Text(card.SchoolName).FontSize(20).Bold();
				header.Item().Text($"{title} · {card.TermName}").FontSize(13).SemiBold();
			});
			page.Content().Column(content =>
			{
				content.Spacing(12);
				content.Item().Column(student =>
				{
					student.Spacing(3);
					student.Item().Text(card.StudentName).FontSize(12).Bold();
					student.Item().Text($"{card.ClassName} · {card.DivisionName}");
				});
				content.Item().Table(table => ComposeRows(table, card));
				content.Item().Column(summary =>
				{
					summary.Spacing(4);
					summary.Item().Text($"Total {Marks(card.ObtainedMarks)} / {Marks(card.TotalMarks)} · {Marks(card.Percentage)}% · Grade {card.Grade}").Bold();
				summary.Item().Text($"Result {card.Result}");
				if (publishedAt.HasValue)
					summary.Item().Text($"Published {publishedAt.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
				});
				if (!string.IsNullOrWhiteSpace(card.Remarks))
					content.Item().Column(remarks =>
					{
						remarks.Spacing(4);
						remarks.Item().Text("Remarks").Bold();
						remarks.Item().Text(card.Remarks);
					});
			});
			page.Footer().AlignCenter().Text(footer =>
			{
				footer.Span("Page ");
				footer.CurrentPageNumber();
			});
		})).GeneratePdf();
	}

	private static void ComposeRows(TableDescriptor table, ReportCardPilotCardDto card)
	{
		table.ColumnsDefinition(columns =>
		{
			columns.RelativeColumn(3);
			columns.RelativeColumn();
			columns.RelativeColumn();
			columns.RelativeColumn();
			columns.RelativeColumn(1.2f);
		});
		table.Header(header =>
		{
			header.Cell().Element(Heading).Text("Subject").Bold();
			header.Cell().Element(Heading).AlignRight().Text("Marks").Bold();
			header.Cell().Element(Heading).AlignRight().Text("Maximum").Bold();
			header.Cell().Element(Heading).Text("Grade").Bold();
			header.Cell().Element(Heading).Text("Status").Bold();
		});
		foreach (var row in card.Rows)
		{
			ComposeRow(table, row, isComponent: false);
			foreach (var paper in row.ComponentRows ?? [])
				ComposeRow(table, paper, isComponent: true);
		}
	}

	private static void ComposeRow(TableDescriptor table, ReportCardPilotRowDto row, bool isComponent)
	{
		IContainer RowCell(IContainer container) => isComponent
			? Cell(container).DefaultTextStyle(style => style.FontSize(9).FontColor(Colors.Grey.Darken3))
			: Cell(container);

		table.Cell().Element(RowCell).PaddingLeft(isComponent ? 12 : 0).Column(subject =>
		{
			subject.Item().Text(row.Subject);
			if (row.ComponentRows is not { Count: > 0 } && row.Components.Count > 0)
				subject.Item().Text(string.Join(", ", row.Components)).FontSize(9).FontColor(Colors.Grey.Darken3);
		});
		table.Cell().Element(RowCell).AlignRight().Text(row.Obtained.HasValue ? Marks(row.Obtained.Value) : "—");
		table.Cell().Element(RowCell).AlignRight().Text(Marks(row.Maximum));
		table.Cell().Element(RowCell).Text(row.Grade ?? "—");
		table.Cell().Element(RowCell).Text(row.Status);
	}

	private static IContainer Heading(IContainer container) => container.Background(Colors.Grey.Lighten3).Padding(6);
	private static IContainer Cell(IContainer container) => container.BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Padding(6);
	private static string Marks(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
