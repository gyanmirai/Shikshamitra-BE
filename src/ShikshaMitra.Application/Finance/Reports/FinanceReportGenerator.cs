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

        var grouping = FinanceReportGrouping.Find(request.ReportType, request.Filters.GroupBy);
        var groupRows = grouping is { Levels.Count: > 0 };
        var readAllRows = exportAllRows || groupRows;

        if (request.ReportType is FinanceReportTypes.FeeDemandSummary or FinanceReportTypes.OutstandingFees
            or FinanceReportTypes.StudentStatement)
            payload = await dueReports.BuildAsync(request, payload, executionScope, readAllRows);
        else if (request.ReportType is FinanceReportTypes.DailyCollections or FinanceReportTypes.ReceiptRegister
            or FinanceReportTypes.PaymentVerification)
            payload = await paymentReports.BuildAsync(request, payload, executionScope, readAllRows);
        else
        {
            var builder = builders.FirstOrDefault(b => b.ReportType == request.ReportType)
                ?? throw new BusinessException(FinanceReportRequestGuard.UnsupportedReportType)
                    .WithData("ReportType", request.ReportType);
            payload = await builder.BuildAsync(request, payload, executionScope, readAllRows);
            foreach (var row in payload.Rows)
                if (row.TryGetValue("ChequeRefNo", out var reference))
                    row["ChequeRefNo"] = FinancePhaseOnePaymentReports.MaskReference(reference);
        }

        return groupRows
            ? FinanceReportGrouping.Apply(payload, request, executionScope, grouping!, exportAllRows)
            : payload;
    }
}
