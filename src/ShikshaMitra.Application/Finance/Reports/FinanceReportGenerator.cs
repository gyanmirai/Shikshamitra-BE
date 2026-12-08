using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Reports.Builders;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Finance.Reports;

public class FinanceReportGenerator(
    IEnumerable<IFinanceReportBuilder> builders,
    FinancePhaseOneDueReports dueReports,
    FinancePhaseOnePaymentReports paymentReports)
    : ITransientDependency
{
    internal IEnumerable<string> GetReportTypes() =>
        FinanceReportTypes.PhaseOne.Concat(builders.Select(builder => builder.ReportType));

    public async Task<FinanceReportPreviewDto> GenerateAsync(
        FinanceReportRequestDto request,
        FinanceReportExecutionScope executionScope,
        bool exportAllRows)
    {
        var payload = new FinanceReportPreviewDto
        {
            ReportType = request.ReportType,
            NormalizedFilters = request.Filters
        };

        if (request.ReportType is FinanceReportTypes.FeeDemandSummary or FinanceReportTypes.OutstandingFees
            or FinanceReportTypes.StudentStatement)
            return await dueReports.BuildAsync(request, payload, executionScope, exportAllRows);

        if (request.ReportType is FinanceReportTypes.DailyCollections or FinanceReportTypes.ReceiptRegister
            or FinanceReportTypes.PaymentVerification)
            return await paymentReports.BuildAsync(request, payload, executionScope, exportAllRows);

        var builder = builders.FirstOrDefault(b => b.ReportType == request.ReportType)
            ?? throw new BusinessException(FinanceReportRequestGuard.UnsupportedReportType)
                .WithData("ReportType", request.ReportType);
        var result = await builder.BuildAsync(request, payload, executionScope, exportAllRows);
        foreach (var row in result.Rows)
            if (row.TryGetValue("ChequeRefNo", out var reference))
                row["ChequeRefNo"] = FinancePhaseOnePaymentReports.MaskReference(reference);
        return result;
    }
}
