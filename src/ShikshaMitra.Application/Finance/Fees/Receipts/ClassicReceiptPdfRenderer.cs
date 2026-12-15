using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Common.PDF;
using ShikshaMitra.HR.Payroll.SalarySlips;

namespace ShikshaMitra.Application.Finance.Fees.Receipts;

/// <summary>The shared classic design for collection, charge and refund documents.</summary>
public static class ClassicReceiptPdfRenderer
{
	private const string Ink = "#222629";
	private const string Muted = "#4B5054";
	private const string Frame = "#73787B";
	private const string Rule = "#B7BBBE";
	private const string SectionFill = "#E7E9EA";
	private const string TotalFill = "#F1F2F3";
	private static string Money(decimal? amount) => amount.HasValue
		? $"₹ {amount.Value.ToString("N2", CultureInfo.GetCultureInfo("en-IN"))}" : "—";

	public static string Period(DateTime? start, DateTime? end, string? fallback = null)
	{
		if (!start.HasValue) return string.IsNullOrWhiteSpace(fallback) ? "—" : fallback;
		var first = start.Value.ToString("MMM yyyy", CultureInfo.InvariantCulture);
		return end.HasValue && (start.Value.Year != end.Value.Year || start.Value.Month != end.Value.Month)
			? $"{first} - {end.Value.ToString("MMM yyyy", CultureInfo.InvariantCulture)}" : first;
	}

	public static byte[] Render(ReceiptDocumentModel model)
	{
		QuestPDF.Settings.License = LicenseType.Community;
		PortablePdfFonts.EnsureRegistered();
		return Document.Create(document => document.Page(page =>
		{
			page.Size(PageSizes.A4);
			page.Margin(36);
			page.Background().Padding(24).Border(.8f).BorderColor(Frame).Extend();
			page.DefaultTextStyle(style => style.FontSize(9).FontColor(Ink).WithPortableFonts());
			page.Header().Element(container => Header(container, model));
			page.Content().PaddingVertical(9).Column(content =>
			{
				content.Spacing(9);
				content.Item().Element(container => FieldSection(container, model.PayerHeading, model.StudentFields));
				if (model.FinancialPositionFields.Count > 0)
					content.Item().Element(container => FieldSection(container,
						model.FinancialPositionHeading ?? "FINANCIAL POSITION", model.FinancialPositionFields));
				content.Item().Element(container => LineTable(container, model));
				content.Item().Element(container => FieldSection(container, "PAYMENT DETAILS", model.PaymentFields));
				content.Item().ShowEntire().Element(container => Closing(container, model));
			});
			page.Footer().BorderTop(.5f).BorderColor(Rule).PaddingTop(5).AlignRight().Text(text =>
			{
				text.DefaultTextStyle(style => style.FontSize(7).FontColor(Muted));
				text.CurrentPageNumber(); text.Span(" / "); text.TotalPages();
			});
		})).GeneratePdf();
	}

	private static void Header(IContainer container, ReceiptDocumentModel model)
	{
		container.Column(header =>
		{
			var logo = model.School.Logo;
			header.Item().MinHeight(54).AlignMiddle().PaddingBottom(10).Row(row =>
			{
				if (logo is { Length: > 0 })
					row.ConstantItem(56).AlignMiddle().Height(45).Image(logo).FitArea();
				row.RelativeItem().AlignMiddle().PaddingHorizontal(8).Column(school =>
				{
					school.Item().AlignCenter().Text(model.School.Name).FontSize(19).Bold();
					if (!string.IsNullOrWhiteSpace(model.School.Address))
						school.Item().PaddingTop(4).AlignCenter().Text(model.School.Address).FontColor(Muted);
				});
				if (logo is { Length: > 0 }) row.ConstantItem(56);
			});
			header.Item().Border(.65f).BorderColor(Frame).Background(SectionFill).PaddingVertical(6).Column(title =>
			{
				title.Item().AlignCenter().Text(model.Title).FontSize(15).Bold();
				if (!string.IsNullOrWhiteSpace(model.AcademicYear))
					title.Item().PaddingTop(3).AlignCenter().Text($"ACADEMIC SESSION {model.AcademicYear}").FontSize(8).FontColor(Muted);
			});

			var fields = new List<ReceiptDocumentField>
			{
				new("Receipt no.", model.Number),
				new("Receipt date", model.Date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture))
			};
			if (!string.IsNullOrWhiteSpace(model.Status))
				fields.Add(new("Status", model.Status));
			header.Item().Border(.55f).BorderColor(Rule).Element(body => Fields(body, fields));
		});
	}

	private static void FieldSection(IContainer container, string title, IReadOnlyList<ReceiptDocumentField> fields)
	{
		container.EnsureSpace(46).Border(.55f).BorderColor(Rule).Column(section =>
		{
			SectionHeading(section.Item(), title);
			section.Item().Element(body => Fields(body, fields));
		});
	}

	private static void SectionHeading(IContainer container, string title)
	{
		container.Background(SectionFill).BorderBottom(.55f).BorderColor(Rule)
			.PaddingHorizontal(8).PaddingVertical(5).Text(title).FontSize(8.5f).Bold();
	}

	private static void Fields(IContainer container, IReadOnlyList<ReceiptDocumentField> fields)
	{
		container.PaddingHorizontal(8).PaddingTop(7).PaddingBottom(1).Table(table =>
		{
			table.ColumnsDefinition(columns => { columns.RelativeColumn(); columns.RelativeColumn(); });
			foreach (var field in fields)
				table.Cell().PaddingRight(10).PaddingBottom(6).Column(column =>
				{
					column.Item().Text(field.Label.ToUpperInvariant()).FontSize(7).Bold().FontColor(Muted);
					column.Item().PaddingTop(2).Text(string.IsNullOrWhiteSpace(field.Value) ? "—" : field.Value).SemiBold();
				});
		});
	}

	private static void LineTable(IContainer container, ReceiptDocumentModel model)
	{
		container.EnsureSpace(65).Border(.55f).BorderColor(Rule).Table(table =>
		{
			table.ColumnsDefinition(columns =>
			{
				columns.ConstantColumn(25); columns.RelativeColumn(2.1f); columns.RelativeColumn(1.7f);
				columns.RelativeColumn(1.25f); columns.RelativeColumn(1.25f); columns.RelativeColumn(1.25f);
			});
			table.Header(header =>
			{
				SectionHeading(header.Cell().ColumnSpan(6), model.IsRefund ? "REFUND BREAKDOWN" : "FEE BREAKDOWN");
				var labels = model.IsRefund ? new[] { "#", "Fee head", "Installment", "Approved", "Refunded", "Pending" }
					: new[] { "#", "Fee head", "Installment", "Total fees", "Paid fees", "Pending fees" };
				for (var i = 0; i < labels.Length; i++)
					TableCell(header.Cell().Background(TotalFill), i).Text(labels[i]).FontSize(8).Bold();
			});
			for (var index = 0; index < model.Lines.Count; index++)
			{
				var line = model.Lines[index];
				var values = new[] { (index + 1).ToString(CultureInfo.InvariantCulture), line.FeeHead, line.Installment,
					Money(line.TotalFees), Money(line.PaidFees), Money(line.PendingFees) };
				for (var i = 0; i < values.Length; i++)
				{
					var cell = TableCell(table.Cell(), i);
					if (i == 1 && !line.PaidFees.HasValue)
						cell.Column(detail =>
						{
							detail.Item().Text(values[i]).FontSize(8.5f);
							detail.Item().PaddingTop(3).Text($"Received: {Money(line.ReceivedAmount)}").FontSize(7.5f).FontColor(Muted);
						});
					else cell.Text(values[i]).FontSize(8.5f);
				}
			}
			var totals = new[] { "TOTAL", Money(Sum(model.Lines.Select(line => line.TotalFees))),
				Money(Sum(model.Lines.Select(line => line.PaidFees))), Money(Sum(model.Lines.Select(line => line.PendingFees))) };
			table.Cell().ColumnSpan(3).Background(SectionFill).PaddingHorizontal(8).PaddingVertical(6).Text(totals[0]).FontSize(8.5f).Bold();
			foreach (var total in totals.Skip(1))
				TableCell(table.Cell().Background(SectionFill), 3, bottomRule: false).Text(total).FontSize(8.5f).Bold();
		});
	}

	private static IContainer TableCell(IContainer container, int column, bool bottomRule = true)
	{
		if (column > 0) container = container.BorderLeft(.45f);
		if (bottomRule) container = container.BorderBottom(.45f);
		container = container.BorderColor(Rule).PaddingHorizontal(6).PaddingVertical(6);
		return column >= 3 ? container.AlignRight() : container;
	}

	private static void Closing(IContainer container, ReceiptDocumentModel model)
	{
		container.Column(summary =>
		{
			summary.Item().Border(.7f).BorderColor(Frame).Column(amount =>
			{
				amount.Item().Background(SectionFill).PaddingHorizontal(8).PaddingVertical(6).Row(row =>
				{
					row.RelativeItem().AlignMiddle().Text(model.AmountLabel ?? (model.IsRefund ? "REFUND AMOUNT" : "AMOUNT RECEIVED"))
						.FontSize(9).Bold();
					row.AutoItem().AlignMiddle().Text(Money(model.Amount)).FontSize(17).Bold();
				});
				amount.Item().BorderTop(.55f).BorderColor(Rule).PaddingHorizontal(8).PaddingVertical(7)
					.Text($"Amount in words: {IndianCurrencyWords.Format(model.Amount)}").SemiBold();
			});
			if (!string.IsNullOrWhiteSpace(model.RelatedReceipt))
				summary.Item().PaddingTop(7).Text($"Source receipt: {model.RelatedReceipt}").FontSize(8).FontColor(Muted);
			summary.Item().PaddingTop(28).AlignRight().Width(145).Column(signature =>
			{
				signature.Item().LineHorizontal(.6f).LineColor(Frame);
				signature.Item().PaddingTop(5).AlignCenter().Text("Authorized signatory").FontSize(8).FontColor(Muted);
			});
		});
	}

	private static decimal? Sum(IEnumerable<decimal?> values)
	{
		var items = values.ToList();
		return items.Count == 0 || items.Any(value => !value.HasValue) ? null : items.Sum(value => value!.Value);
	}
}
