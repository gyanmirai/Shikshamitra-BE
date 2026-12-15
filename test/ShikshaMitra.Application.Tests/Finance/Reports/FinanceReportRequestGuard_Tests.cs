using System;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Reports;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Finance.Reports;

public class FinanceReportRequestGuard_Tests
{
    private readonly FinanceReportRequestGuard _guard = new();

    [Theory]
    [InlineData(FinanceReportTypes.StudentStatement, "installment")]
    [InlineData(FinanceReportTypes.DailyCollections, "paymentMethod")]
    [InlineData(FinanceReportTypes.ReceiptRegister, "receiptBook")]
    [InlineData(FinanceReportTypes.PaymentVerification, "ageingBucket")]
    [InlineData(FinanceReportTypes.FeeCollectionBatchAndMonthwise, "calendarQuarter")]
    [InlineData(FinanceReportTypes.FeeCollectionBatchwise, "organization")]
    [InlineData(FinanceReportTypes.FeeCollectionMonthAndFeeHeadwise, "calendarQuarter")]
    [InlineData(FinanceReportTypes.FeeCollectionStudentWithFeewise, "classDivision")]
    [InlineData(FinanceReportTypes.FeeListChequeClearDateWise, "clearanceMonth")]
    [InlineData(FinanceReportTypes.FeeMonthlyRegister, "organizationClassDivision")]
    [InlineData(FinanceReportTypes.BankDepositReport, "recordedAccount")]
    [InlineData(FinanceReportTypes.ClasswiseFeeSetup, "feeModule")]
    [InlineData(FinanceReportTypes.CustomGroupReceiptList, "paymentMethod")]
    [InlineData(FinanceReportTypes.FeeRegisterAllStudent, "classDivision")]
    public void Accepts_groupings_supported_by_each_reports_rows(string reportType, string groupBy)
    {
        var request = ValidRequest();
        request.ReportType = reportType;
        request.Filters.AcademicYearIds = [Guid.NewGuid()];
        request.Filters.StudentId = Guid.NewGuid();
        request.Filters.GroupBy = groupBy;

        _guard.ValidateAndNormalize(request);

        request.Filters.GroupBy.ShouldBe(groupBy);
    }

    [Fact]
    public void Rejects_grouping_when_legacy_report_has_no_matching_row_dimension()
    {
        var request = ValidRequest();
        request.ReportType = FinanceReportTypes.FeeCollectionMonthAndFeeHeadwise;
        request.Filters.GroupBy = "feeHead";

        Should.Throw<BusinessException>(() => _guard.ValidateAndNormalize(request))
            .Data["Field"].ShouldBe("GroupBy");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("none", null)]
    [InlineData("classDivision", "classDivision")]
    [InlineData("organizationClassDivision", "organizationClassDivision")]
    [InlineData("feeHead", "feeHead")]
    public void Should_Normalize_Supported_Outstanding_Groupings(string? selection, string? expected)
    {
        var request = ValidRequest();
        request.ReportType = FinanceReportTypes.OutstandingFees;
        request.Filters.AcademicYearIds = [Guid.NewGuid()];
        request.Filters.GroupBy = selection;

        _guard.ValidateAndNormalize(request);

        request.Filters.GroupBy.ShouldBe(expected);
    }

    [Theory]
    [InlineData(FinanceReportTypes.OutstandingFees, "collectionGroup")]
    [InlineData(FinanceReportTypes.OutstandingFees, "receiptBook")]
    [InlineData(FinanceReportTypes.FeeDemandSummary, "organizationClassDivision")]
    public void Should_Reject_Unsupported_Report_Groupings(string report, string grouping)
    {
        var request = ValidRequest();
        request.ReportType = report;
        request.Filters.AcademicYearIds = [Guid.NewGuid()];
        request.Filters.GroupBy = grouping;

        Should.Throw<BusinessException>(() => _guard.ValidateAndNormalize(request))
            .Data["Field"].ShouldBe("GroupBy");
    }

    [Theory]
    [InlineData("Fee demand and collection summary")]
    [InlineData("Outstanding fees and ageing")]
    [InlineData("Student fee statement")]
    [InlineData("Daily collection register")]
    [InlineData("Receipt register and corrections")]
    [InlineData("Payment verification and clearing ageing")]
    public void Should_Accept_Phase_One_Report_Types(string reportType)
    {
        var request = ValidRequest();
        request.ReportType = reportType;
        request.Filters.AcademicYearIds = [Guid.NewGuid()];
        request.Filters.FromDate = new DateTime(2026, 11, 1);
        request.Filters.ToDate = new DateTime(2026, 11, 18);
        request.Filters.StudentId = Guid.NewGuid();

        _guard.ValidateAndNormalize(request);

        request.ReportType.ShouldBe(reportType);
    }

    [Fact]
    public async Task Should_Write_A_Decimal_Amount_As_A_Numeric_Excel_Cell()
    {
        var data = new FinanceReportPreviewDto
        {
            ReportType = "Daily collection register",
            Columns = [new() { Id = "Amount", Label = "Amount (INR)", Kind = "money" }],
            Rows = [new() { ["Amount"] = "103.25" }]
        };

        var bytes = await new FinanceExcelService().GenerateReportExcelAsync(data);
        using var stream = new System.IO.MemoryStream(bytes);
        using var workbook = new ClosedXML.Excel.XLWorkbook(stream);
        workbook.Worksheet(1).Cell(2, 1).GetDouble().ShouldBe(103.25);
    }

    [Fact]
    public void Should_Normalize_A_Valid_Request()
    {
        var yearId = Guid.NewGuid();
        var request = new FinanceReportRequestDto
        {
            ReportType = $"  {FinanceReportTypes.FeeCollectionBatchwise}  ",
            Format = " PDF ",
            Filters = new FinanceReportFilterDto
            {
                AcademicYearIds = [yearId, yearId],
                Months = [12, 1, 12]
            }
        };

        _guard.ValidateAndNormalize(request);

        request.ReportType.ShouldBe(FinanceReportTypes.FeeCollectionBatchwise);
        request.Format.ShouldBe("pdf");
        request.Filters.AcademicYearIds.ShouldBe([yearId]);
        request.Filters.Months.ShouldBe([1, 12]);
    }

    [Theory]
    [InlineData(0, 50)]
    [InlineData(1, 0)]
    [InlineData(1, 501)]
    public void Should_Reject_Invalid_Pagination(int page, int pageSize)
    {
        var request = ValidRequest();
        request.Page = page;
        request.PageSize = pageSize;

        var error = Should.Throw<BusinessException>(() => _guard.ValidateAndNormalize(request));

        error.Code.ShouldBe(FinanceReportRequestGuard.InvalidRequest);
    }

    [Fact]
    public void Should_Reject_Unsupported_Report_Type()
    {
        var request = ValidRequest();
        request.ReportType = "Give me every finance table";

        var error = Should.Throw<BusinessException>(() => _guard.ValidateAndNormalize(request));

        error.Code.ShouldBe(FinanceReportRequestGuard.UnsupportedReportType);
    }

    [Fact]
    public void Should_Reject_Invalid_Months_And_Date_Ranges()
    {
        var invalidMonth = ValidRequest();
        invalidMonth.Filters.Months = [0, 13];
        Should.Throw<BusinessException>(() => _guard.ValidateAndNormalize(invalidMonth))
            .Code.ShouldBe(FinanceReportRequestGuard.InvalidRequest);

        var invalidDates = ValidRequest();
        invalidDates.Filters.FromDate = new DateTime(2026, 9, 2);
        invalidDates.Filters.ToDate = new DateTime(2026, 9, 1);
        Should.Throw<BusinessException>(() => _guard.ValidateAndNormalize(invalidDates))
            .Code.ShouldBe(FinanceReportRequestGuard.InvalidRequest);
    }

    [Theory]
    [InlineData(FinanceReportTypes.FeeCollectionBatchwise, true)]
    [InlineData(FinanceReportTypes.FeeCollectionBatchAndMonthwise, true)]
    [InlineData(FinanceReportTypes.FeeCollectionMonthAndFeeHeadwise, true)]
    [InlineData(FinanceReportTypes.FeeMonthlyRegister, false)]
    public void Should_Identify_Reports_That_Require_Year_Wide_Access(
        string reportType,
        bool expected)
    {
        FinanceReportRequestGuard.RequiresAcademicYearWideScope(reportType).ShouldBe(expected);
    }

    private static FinanceReportRequestDto ValidRequest() => new()
    {
        ReportType = FinanceReportTypes.FeeMonthlyRegister,
        Format = "excel",
        Page = 1,
        PageSize = 50
    };
}
