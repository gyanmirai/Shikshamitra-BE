using System.Collections.Generic;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using static ShikshaMitra.Finance.Reports.FinanceReportPdfTableStyle;

namespace ShikshaMitra.Finance.Reports;

internal static class FinanceOutstandingPdfTable
{
    public static void Compose(IContainer container, FinanceReportPreviewDto data, FinanceOutstandingReportDto report)
    {
        container.Column(content =>
        {
            if (data.Rows.Count == 0)
            {
                content.Item().PaddingTop(14).Text("No outstanding fees match the selected filters.");
                content.Item().PaddingTop(6)
                    .Text($"Grand total outstanding (INR): {Money(report.Totals.Outstanding)}").Bold();
                return;
            }

            var grandTotal = new TableTotal("Grand total for positive-balance dues", report.Totals, IsGrandTotal: true);
            if (report.Groups.Count == 0)
                content.Item().Element(body => DetailTable(body, data, 0, data.Rows.Count, [grandTotal]));
            else
                ComposeGroups(content, data, report.Groups, depth: 0, [grandTotal]);
        });
    }

    private static void ComposeGroups(ColumnDescriptor content, FinanceReportPreviewDto data,
        IReadOnlyList<FinanceOutstandingGroupDto> groups, int depth, IReadOnlyList<TableTotal> closingTotals)
    {
        for (var index = 0; index < groups.Count; index++)
        {
            var group = groups[index];
            var remainingTotals = index == groups.Count - 1 ? closingTotals : [];
            content.Item().Element(body => Group(body, data, group, depth, remainingTotals));
        }
    }

    private static void Group(IContainer container, FinanceReportPreviewDto data, FinanceOutstandingGroupDto group,
        int depth, IReadOnlyList<TableTotal> closingTotals)
    {
        TableTotal[] totals = [new($"Subtotal - {group.Label}", group.Totals), .. closingTotals];
        container.PaddingTop(3).Decoration(decoration =>
        {
            GroupHeading(decoration.Before(), group.Label, depth);
            decoration.Content().Column(body =>
            {
                if (group.Children.Count == 0)
                    body.Item().Element(rows => DetailTable(rows, data, group.StartRow, group.RowCount, totals));
                else
                    ComposeGroups(body, data, group.Children, depth + 1, totals);
            });
        });
    }

    private static void DetailTable(IContainer container, FinanceReportPreviewDto data, int start, int count,
        IReadOnlyList<TableTotal> totals)
    {
        container.Table(table =>
        {
            DefineColumns(table, data.Columns);
            ColumnHeadings(table, data.Columns);

            var last = start + count - 1;
            for (var index = start; index < last; index++)
                DetailRow(table, data.Columns, data.Rows[index]);

            // Keep closing totals with the final detail so a page never contains only totals.
            table.Cell().ColumnSpan((uint)data.Columns.Count).ShowEntire().Column(tail =>
            {
                tail.Item().Table(detail =>
                {
                    DefineColumns(detail, data.Columns);
                    DetailRow(detail, data.Columns, data.Rows[last]);
                });
                foreach (var total in totals)
                    tail.Item().Element(cell => TotalTable(cell, data.Columns, total));
            });
        });
    }

    private static void TotalTable(IContainer container, List<FinanceReportColumnDto> columns, TableTotal total)
    {
        container.Background(total.IsGrandTotal ? Colors.Grey.Lighten2 : Colors.Grey.Lighten4)
            .BorderTop(total.IsGrandTotal ? 1 : 0.5f).BorderColor(Colors.Grey.Darken1).Table(table =>
        {
            DefineColumns(table, columns);
            var netIndex = columns.FindIndex(column => column.Id == "Net");
            table.Cell().ColumnSpan((uint)netIndex).Padding(4).Text(total.Label).Bold();
            foreach (var column in columns.Skip(netIndex))
            {
                decimal? amount = column.Id switch
                {
                    "Net" => total.Amounts.Net,
                    "Applied" => total.Amounts.Applied,
                    "Outstanding" => total.Amounts.Outstanding,
                    _ => null
                };
                Cell(table.Cell(), column, columns.Count).Text(amount.HasValue ? Money(amount.Value) : "").Bold();
            }
        });
    }

    private sealed record TableTotal(string Label, FinanceOutstandingTotalsDto Amounts, bool IsGrandTotal = false);
}
