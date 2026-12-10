using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Finance.Reports;

public class FinanceReportPdfLayout_Tests
{
    [Fact]
    public void Queued_pdf_uses_only_the_effective_organization_and_saved_filter_names()
    {
        var year = new AcademicYear(Guid.NewGuid(), null, "2026–2027", new(2026, 4, 1), new(2027, 3, 31));
        var board = Guid.NewGuid();
        var medium = Guid.NewGuid();
        var primary = Guid.NewGuid();
        var secondary = Guid.NewGuid();
        var classId = Guid.NewGuid();
        FinanceReportHierarchyOption[] hierarchy =
        [
            new(year.Id, year.Name, board, "CBSE", medium, "English", primary, "Primary", classId, "Class 3", []),
            new(year.Id, year.Name, board, "CBSE", medium, "English", secondary, "Secondary", Guid.NewGuid(), "Class 8", [])
        ];
        var request = new FinanceReportRequestDto
        {
            ReportType = FinanceReportTypes.ReceiptRegister,
            Format = "pdf",
            Filters = new() { AcademicYearIds = [year.Id] }
        };

        FinanceReportScopeService.PdfScope(request, [year], hierarchy).Identity.ShouldBeNull();
        request.Filters.ClassIds = [classId];
        var scope = FinanceReportScopeService.PdfScope(request, [year], hierarchy);
        var restored = JsonSerializer.Deserialize<FinanceReportPdfScope>(JsonSerializer.Serialize(scope))!;
        restored.Identity.ShouldBe(new FinanceReportIdentityScope(year.Id, board, medium, primary));
        restored.AcademicYears.ShouldBe([year.Name]);
        restored.AppliedFilters.ShouldBe(["Class: Class 3"]);
    }

    [Theory]
    [InlineData(FinanceReportTypes.ReceiptRegister, 120, true, "receipt-register-grouped")]
    [InlineData(FinanceReportTypes.PaymentVerification, 5, false, "payment-verification-flat")]
    [InlineData(FinanceReportTypes.BankDepositReport, 0, false, "bank-deposit-empty")]
    public async Task Fees_and_accounts_use_the_branded_pdf_template(string reportType, int rowCount,
        bool grouped, string artifactName)
    {
        var data = new FinanceReportPreviewDto
        {
            ReportType = reportType,
            NormalizedFilters = new() { FromDate = new(2026, 6, 1), ToDate = new(2026, 6, 30) },
            Columns =
            [
                new() { Id = "ReceiptNo", Label = "Receipt no." }, new() { Id = "Date", Label = "Date (IST)" },
                new() { Id = "Book", Label = "Receipt book" }, new() { Id = "Payer", Label = "Payer" },
                new() { Id = "Class", Label = "Class" }, new() { Id = "Division", Label = "Division" },
                new() { Id = "Method", Label = "Payment method" }, new() { Id = "Kind", Label = "Document kind" },
                new() { Id = "Status", Label = "Status" }, new() { Id = "Amount", Label = "Amount (INR)", Kind = "money" },
                new() { Id = "LinkedReceipt", Label = "Linked receipt no." }, new() { Id = "Reason", Label = "Recorded reason" }
            ],
            Rows = Enumerable.Range(1, rowCount).Select(index => new Dictionary<string, string?>
            {
                ["ReceiptNo"] = $"FIN-2026-{index:D6}", ["Date"] = "2026-06-24", ["Book"] = "General Fees",
                ["Payer"] = "Sample Student With A Very Long Full Admission Name", ["Class"] = "Class 3",
                ["Division"] = "A", ["Method"] = "Bank transfer", ["Kind"] = "Official", ["Status"] = "Verified",
                ["Amount"] = "123456.78", ["Reason"] = "Verified against the school bank account statement."
            }).ToList()
        };
        if (grouped)
        {
            var division = new FinanceReportGroupDto("Division: A", 0, rowCount, []);
            var @class = new FinanceReportGroupDto("Class: Class 3", 0, rowCount, [division]);
            data.Grouping = new("Organization → Class → Division", [new("Organization: Primary", 0, rowCount, [@class])]);
        }

        var institute = new SchoolBrandingDto
        {
            SchoolName = "Sample Institute", AddressLines = ["School Road", "Surat, Gujarat 395001"],
            SchoolPhone = "+91 00000 00000", SchoolEmail = "office@example.test"
        };
        var logo = grouped ? SchoolIdentityTestImage.Png(64, 64) : null;
        var pdf = await new FinancePdfService().GenerateReportPdfAsync(data, new(institute, logo),
            new(["2026–2027"], null, ["Class: Class 3"]));
        Encoding.ASCII.GetString(pdf, 0, 5).ShouldBe("%PDF-");

        var output = Environment.GetEnvironmentVariable("FINANCE_REPORT_VERIFY_ARTIFACTS");
        if (!string.IsNullOrWhiteSpace(output))
        {
            Directory.CreateDirectory(output);
            await File.WriteAllBytesAsync(Path.Combine(output, $"{artifactName}.pdf"), pdf);
        }
    }
}
