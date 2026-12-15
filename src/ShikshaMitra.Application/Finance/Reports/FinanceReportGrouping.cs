using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Report = ShikshaMitra.Finance.Reports.FinanceReportTypes;

namespace ShikshaMitra.Finance.Reports;

internal static class FinanceReportGrouping
{
    private const string KeyPrefix = "__group_";
    private static readonly Dimension Class = ById("Class", "Class");
    private static readonly Dimension Division = ById("Division", "Division");
    private static readonly Dimension Organization = new("Organization", (row, scope) =>
    {
        var key = row.GetValueOrDefault(KeyPrefix + "Organization");
        var name = Guid.TryParse(key, out var id) ? scope.OrganizationNames?.GetValueOrDefault(id) : null;
        return (key, name);
    });
    private static readonly Choice ClassDivision = new("classDivision", "Class → Division", [Class, Division]);
    private static readonly Choice OrganizationClassDivision = new(
        "organizationClassDivision", "Organization → Class → Division", [Organization, Class, Division]);
    private static readonly Choice FeeHead = new("feeHead", "Fee head", [ById("Fee head", "FeeHead")]);
    private static readonly Choice PaymentMethod = ByValue("paymentMethod", "Payment method", "Method");
    private static readonly Choice Status = ByValue("status", "Verification status", "Status");
    private static readonly Choice CalendarQuarter = new("calendarQuarter", "Calendar quarter",
        [new("Calendar quarter", (row, _) =>
        {
            var quarter = int.TryParse(row.GetValueOrDefault("MonthIndex"), out var month) && month is >= 1 and <= 12
                ? $"Q{(month - 1) / 3 + 1}" : null;
            return (quarter, quarter);
        })]);

    private static readonly IReadOnlyDictionary<string, Choice[]> Choices = new Dictionary<string, Choice[]>
    {
        [Report.FeeDemandSummary] = [new("classDivision", "Class and division", []), FeeHead with { Levels = [] }],
        [Report.OutstandingFees] = [ClassDivision with { Levels = [] }, OrganizationClassDivision with { Levels = [] }, FeeHead with { Levels = [] }],
        [Report.StudentStatement] = [FeeHead, ByValue("installment", "Installment", "Installment")],
        [Report.DailyCollections] = [PaymentMethod, Status, ClassDivision, OrganizationClassDivision],
        [Report.ReceiptRegister] = [new("receiptBook", "Receipt book", [ById("Receipt book", "Book")]),
            ByValue("receiptKind", "Document kind", "Kind"), ByValue("status", "Document status", "Status"),
            ClassDivision, OrganizationClassDivision],
        [Report.PaymentVerification] = [PaymentMethod, Status, ByValue("ageingBucket", "Pending age", "AgeingBucket")],
        [Report.FeeCollectionBatchAndMonthwise] = [CalendarQuarter],
        [Report.FeeCollectionBatchwise] = [new("organization", "Organization", [Organization])],
        [Report.FeeCollectionMonthAndFeeHeadwise] = [CalendarQuarter],
        [Report.FeeCollectionStudentWithFeewise] = [ClassDivision, OrganizationClassDivision],
        [Report.FeeListChequeClearDateWise] = [ByMonth("clearanceMonth", "Clearance month", "ClearDate"),
            ByValue("paymentMethod", "Payment method", "PayType")],
        [Report.FeeMonthlyRegister] = [ClassDivision, OrganizationClassDivision],
        [Report.BankDepositReport] = [ByValue("recordedAccount", "Recorded account", "Account"),
            ByMonth("receiptMonth", "Receipt month", "ReceiptDate")],
        [Report.ClasswiseFeeSetup] = [ByValue("feeModule", "Fee module", KeyPrefix + "FeeModule")],
        [Report.CustomGroupReceiptList] = [ByValue("paymentMethod", "Payment method", "PayType")],
        [Report.FeeRegisterAllStudent] = [ClassDivision, OrganizationClassDivision]
    };

    public static IReadOnlyList<FinanceReportGroupingOptionDto> Options(string reportType)
    {
        var options = Choices[reportType].Select(choice => new FinanceReportGroupingOptionDto(choice.Id, choice.Label));
        return reportType == Report.FeeDemandSummary ? options.ToList() : [new("none", "No grouping"), .. options];
    }

    public static Choice? Find(string reportType, string? id) =>
        id == null ? null : Choices[reportType].FirstOrDefault(choice => choice.Id == id);

    public static void StampPlacement(Dictionary<string, string?> row, FinanceReportFilterDto filters, FinanceReportPayer payer)
    {
        if (filters.GroupBy is not ("classDivision" or "organizationClassDivision"))
            return;
        Stamp(row, "Class", payer.StandardId?.ToString());
        Stamp(row, "Division", payer.DivisionId?.ToString());
        Stamp(row, "Organization", payer.OrganizationId?.ToString());
    }

    public static void Stamp(Dictionary<string, string?> row, string dimension, string? key) =>
        row[KeyPrefix + dimension] = key;

    public static FinanceReportPreviewDto Apply(FinanceReportPreviewDto report, FinanceReportRequestDto request,
        FinanceReportExecutionScope scope, Choice choice, bool exportAllRows)
    {
        var sortedRows = new List<Dictionary<string, string?>>(report.Rows.Count);
        var groups = BuildGroups(report.Rows, 0);
        var start = (long)(request.Page - 1) * request.PageSize;
        var rows = exportAllRows ? sortedRows : start >= sortedRows.Count ? [] :
            sortedRows.Skip((int)start).Take(request.PageSize).ToList();

        report.Page = exportAllRows ? 1 : request.Page;
        report.PageSize = exportAllRows ? sortedRows.Count : request.PageSize;
        report.TotalCount = sortedRows.Count;
        report.Rows = rows;
        report.Grouping = new(choice.Label, exportAllRows ? groups : VisibleGroups(groups, start, start + rows.Count));
        return report;

        List<FinanceReportGroupDto> BuildGroups(IEnumerable<Dictionary<string, string?>> source, int depth)
        {
            if (depth == choice.Levels.Count)
            {
                foreach (var row in source)
                {
                    foreach (var key in row.Keys.Where(key => key.StartsWith(KeyPrefix, StringComparison.Ordinal)).ToArray())
                        row.Remove(key);
                    if (row.ContainsKey("SrNo"))
                        row["SrNo"] = (sortedRows.Count + 1).ToString(CultureInfo.InvariantCulture);
                    sortedRows.Add(row);
                }
                return [];
            }

            var dimension = choice.Levels[depth];
            var partitions = source.Select(row => (row, key: dimension.Project(row, scope)))
                .GroupBy(item => item.key.Id)
                .OrderBy(group => group.First().key.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Key, StringComparer.Ordinal);
            var result = new List<FinanceReportGroupDto>();
            foreach (var partition in partitions)
            {
                var label = $"{dimension.Label}: {partition.First().key.Label ?? "Unassigned"}";
                var offset = sortedRows.Count;
                var children = BuildGroups(partition.Select(item => item.row), depth + 1);
                result.Add(new(label, offset, sortedRows.Count - offset, children));
            }
            return result;
        }
    }

    private static List<FinanceReportGroupDto> VisibleGroups(IReadOnlyList<FinanceReportGroupDto> groups, long start, long end) =>
        groups.Where(group => group.StartRow < end && group.StartRow + group.RowCount > start)
            .Select(group => group with { Children = VisibleGroups(group.Children, start, end) }).ToList();

    private static Dimension ById(string label, string column) => new(label, (row, _) =>
        (row.GetValueOrDefault(KeyPrefix + column), row.GetValueOrDefault(column)));

    private static Choice ByValue(string id, string label, string column) => new(id, label,
        [new(label, (row, _) =>
        {
            var value = row.GetValueOrDefault(column);
            var group = string.IsNullOrWhiteSpace(value) ? null : value;
            return (group, group);
        })]);

    private static Choice ByMonth(string id, string label, string column) => new(id, label,
        [new(label, (row, _) =>
        {
            var value = DateOnly.TryParseExact(row.GetValueOrDefault(column), "dd/MM/yyyy", CultureInfo.CurrentCulture,
                DateTimeStyles.None, out var date) ? date.ToString("yyyy-MM", CultureInfo.InvariantCulture) : null;
            return (value, value);
        })]);

    internal sealed record Choice(string Id, string Label, IReadOnlyList<Dimension> Levels);

    internal sealed record Dimension(string Label,
        Func<Dictionary<string, string?>, FinanceReportExecutionScope, (string? Id, string? Label)> Project);
}
