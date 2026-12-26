using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ShikshaMitra.Common;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Finance.Reports;

public class FinanceExcelService : ITransientDependency
{
    public Task<byte[]> GenerateReportExcelAsync(FinanceReportPreviewDto data, string worksheetName = "Finance report")
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet(worksheetName);
        for (var index = 0; index < data.Columns.Count; index++)
        {
            var column = data.Columns[index];
            sheet.Cell(1, index + 1).Value = column.Label;
            sheet.Column(index + 1).Width = Math.Clamp(column.Label.Length + 3, 15, 36);
            if (column.Kind == "money")
                sheet.Column(index + 1).Style.NumberFormat.Format = "#,##0.00";
        }
        sheet.Row(1).Style.Font.Bold = true;
        sheet.SheetView.FreezeRows(1);
        var headings = new Dictionary<int, List<(string Label, int Depth)>>();
        if (data.Grouping is { } grouping)
            AddHeadings(grouping.Groups, 0);

        var worksheetRow = 2;
        for (var rowIndex = 0; rowIndex < data.Rows.Count; rowIndex++)
        {
            if (headings.TryGetValue(rowIndex, out var section))
                foreach (var (label, depth) in section)
                {
                    var heading = sheet.Cell(worksheetRow++, 1);
                    heading.Value = label;
                    heading.Style.Font.Bold = true;
                    heading.Style.Alignment.Indent = depth;
                }

            var row = data.Rows[rowIndex];
            for (var index = 0; index < data.Columns.Count; index++)
            {
                var column = data.Columns[index];
                if (!row.TryGetValue(column.Id, out var value) || value == null)
                    continue;
                var cell = sheet.Cell(worksheetRow, index + 1);
                if (column.Kind is "money" or "number" &&
                    decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
                    cell.Value = (double)amount;
                else
                {
                    var text = ReportPlainText.Convert(value);
                    cell.Value = text;
                    if (text.Contains('\n')) cell.Style.Alignment.WrapText = true;
                }
            }
            worksheetRow++;
        }
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return Task.FromResult(stream.ToArray());

        void AddHeadings(IReadOnlyList<FinanceReportGroupDto> groups, int depth)
        {
            foreach (var group in groups)
            {
                if (!headings.TryGetValue(group.StartRow, out var section))
                    headings[group.StartRow] = section = [];
                section.Add((group.Label, depth));
                AddHeadings(group.Children, depth + 1);
            }
        }
    }
}
