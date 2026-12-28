using System;
using System.Collections.Generic;
using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Common;

namespace ShikshaMitra.Finance.Reports;

internal static class FinanceReportPdfTableStyle
{
    private static readonly CultureInfo IndianCulture = CultureInfo.GetCultureInfo("en-IN");

    public static void DefineColumns(TableDescriptor table, IReadOnlyList<FinanceReportColumnDto> columns) =>
        table.ColumnsDefinition(definition =>
        {
            foreach (var column in columns)
                definition.RelativeColumn(column.Id switch
                {
                    "Student" or "StudentName" or "Payer" or "FeeHead" or "FeeName" or "Reason" => 2f,
                    "Division" or "SrNo" => 0.65f,
                    "Installment" or "Net" or "Applied" or "Outstanding" or "ReceiptNo" or "LinkedReceipt"
                        or "ReceiptBook" or "Book" => 1.22f,
                    "DaysOverdue" => 0.76f,
                    _ => 1f
                });
        });

    public static void ColumnHeadings(TableDescriptor table, IReadOnlyList<FinanceReportColumnDto> columns) =>
        table.Header(header =>
        {
            foreach (var column in columns)
            {
                var cell = Cell(header.Cell().Background(Colors.Grey.Lighten4), column, columns.Count)
                    .BorderBottom(0.7f).BorderColor(Colors.Grey.Darken1);
                cell.Text(column.Label).Bold();
            }
        });

    public static void GroupHeading(IContainer container, string label, int depth) =>
        container.Background(depth == 0 ? Colors.Grey.Lighten2 : Colors.Grey.Lighten3)
            .PaddingLeft(5 + 12 * depth).PaddingRight(5).PaddingVertical(4).Text(label).Bold();

    public static void DetailRow(TableDescriptor table, IReadOnlyList<FinanceReportColumnDto> columns,
        IReadOnlyDictionary<string, string?> row)
    {
        foreach (var column in columns)
        {
            var value = row.GetValueOrDefault(column.Id);
            if (column.Kind == "money" && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
                value = Money(amount);
            Cell(table.Cell().BorderBottom(0.4f).BorderColor(Colors.Grey.Lighten2), column, columns.Count)
                .ShowEntire().Text(ReportPlainText.Convert(value));
        }
    }

    public static IContainer Cell(IContainer container, FinanceReportColumnDto column, int columnCount)
    {
        var horizontalPadding = Math.Min(5f, 75f / columnCount);
        var cell = container.BorderRight(0.35f).BorderColor(Colors.Grey.Lighten2)
            .PaddingHorizontal(horizontalPadding).PaddingVertical(4);
        return IsNumeric(column) ? cell.AlignRight() : cell;
    }

    public static string Money(decimal amount) => amount.ToString("N2", IndianCulture);

    private static bool IsNumeric(FinanceReportColumnDto column) =>
        column.Kind is "money" or "number" || column.Id is "Amount" or "Total" ||
        column.Id.StartsWith("FH_", StringComparison.Ordinal) || column.Id.StartsWith("M_", StringComparison.Ordinal) ||
        column.Id.StartsWith("STD_", StringComparison.Ordinal) || column.Id.StartsWith("Cash_", StringComparison.Ordinal) ||
        column.Id.StartsWith("Gateway_", StringComparison.Ordinal) || column.Id.StartsWith("Total_", StringComparison.Ordinal);
}
