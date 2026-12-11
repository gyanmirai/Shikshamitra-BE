using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ShikshaMitra.Finance.Reports.Builders;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Finance.Reports;

public class FinanceReportGrouping_Tests
{
    [Fact]
    public void Every_supported_report_exposes_a_valid_grouping()
    {
        foreach (var reportType in FinanceReportRequestGuard.SupportedReportTypes)
        {
            var options = FinanceReportGrouping.Options(reportType);
            options.ShouldContain(option => option.Id != "none");
            options.Select(option => option.Id).Distinct().Count().ShouldBe(options.Count);
            options[0].Id.ShouldBe(reportType == FinanceReportTypes.FeeDemandSummary ? "classDivision" : "none");
        }
    }

    [Fact]
    public async Task Groups_use_stable_ids_before_pagination_and_keep_export_rows_and_amounts()
    {
        var builder = new LearnerReport();
        var generator = new FinanceReportGenerator([builder], null!, null!);
        var request = new FinanceReportRequestDto
        {
            ReportType = builder.ReportType,
            Page = 2,
            PageSize = 1,
            Filters = new() { GroupBy = "organizationClassDivision" }
        };
        new FinanceReportRequestGuard().ValidateAndNormalize(request);
        var scope = new FinanceReportExecutionScope
        {
            OrganizationNames = new() { [builder.Organization] = "Primary" }
        };

        var preview = await generator.GenerateAsync(request, scope, exportAllRows: false);
        var export = await generator.GenerateAsync(request, scope, exportAllRows: true);

        preview.TotalCount.ShouldBe(3);
        preview.Rows.Single().ShouldBe(export.Rows[1]);
        var group = preview.Grouping!.Groups.ShouldHaveSingleItem();
        group.Label.ShouldBe("Organization: Primary");
        var activeClass = group.Children.ShouldHaveSingleItem();
        activeClass.StartRow.ShouldBe(0);
        activeClass.RowCount.ShouldBe(2);
        var classes = export.Grouping!.Groups.Single().Children;
        classes.Count.ShouldBe(2);
        classes.Select(item => item.Label).ShouldBe(["Class: Class 1", "Class: Class 1"]);
        export.Rows.ShouldAllBe(row => row.Keys.Count == 3 && row["Amount"] == "10.25");

        using var workbook = new XLWorkbook(new MemoryStream(await new FinanceExcelService().GenerateReportExcelAsync(export)));
        var sheet = workbook.Worksheet(1);
        sheet.Cell(2, 1).GetString().ShouldBe("Organization: Primary");
        sheet.Cell(3, 1).GetString().ShouldBe("Class: Class 1");
        sheet.Cell(4, 1).GetString().ShouldBe("Division: A");
        sheet.Cell(5, 3).GetDouble().ShouldBe(10.25d);
        var pdf = await new FinancePdfService().GenerateReportPdfAsync(export);
        Encoding.ASCII.GetString(pdf, 0, 5).ShouldBe("%PDF-");
    }

    private sealed class LearnerReport : IFinanceReportBuilder
    {
        public Guid Organization { get; } = Guid.NewGuid();
        public string ReportType => FinanceReportTypes.FeeMonthlyRegister;

        public Task<FinanceReportPreviewDto> BuildAsync(FinanceReportRequestDto request, FinanceReportPreviewDto payload,
            FinanceReportExecutionScope executionScope, bool exportAllRows)
        {
            exportAllRows.ShouldBeTrue();
            var first = new Guid("00000000-0000-0000-0000-000000000001");
            var second = new Guid("00000000-0000-0000-0000-000000000002");
            payload.Columns = [new() { Id = "Class", Label = "Class" }, new() { Id = "Division", Label = "Division" },
                new() { Id = "Amount", Label = "Amount (INR)", Kind = "money" }];
            payload.Rows = [Row(second), Row(first), Row(first)];
            return Task.FromResult(payload);

            Dictionary<string, string?> Row(Guid id)
            {
                var row = new Dictionary<string, string?> { ["Class"] = "Class 1", ["Division"] = "A", ["Amount"] = "10.25" };
                FinanceReportGrouping.StampPlacement(row, request.Filters,
                    new(null, null, "Sample payer", null, null, id, Guid.Empty) { OrganizationId = Organization });
                return row;
            }
        }
    }
}
