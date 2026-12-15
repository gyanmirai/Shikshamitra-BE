using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ShikshaMitra.Finance.Reports;

internal static class FinanceReportPdfMetadata
{
    public static IEnumerable<string> HeaderLine(FinanceReportPreviewDto data, FinanceReportPdfScope? scope)
    {
        if (data.Outstanding is { } outstanding)
        {
            if (!string.IsNullOrWhiteSpace(outstanding.AcademicYear))
                yield return $"Academic year {outstanding.AcademicYear}";
            yield return $"Balance as of {outstanding.BalanceDate:dd MMM yyyy} IST";
            yield return $"Group by: {outstanding.Grouping}";
            yield break;
        }

        if (scope?.AcademicYears is { Count: > 0 } years)
            yield return $"Academic {(years.Count == 1 ? "year" : "years")} {string.Join(", ", years)}";
        if (DateOnly.TryParseExact(data.Rows.FirstOrDefault()?.GetValueOrDefault("BalanceDate"), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var balanceDate))
            yield return $"Balance as of {balanceDate:dd MMM yyyy} IST";

        var grouping = data.Grouping?.Label;
        if (data.ReportType == FinanceReportTypes.FeeDemandSummary)
            grouping = FinanceReportGrouping.Find(data.ReportType, data.NormalizedFilters.GroupBy ?? "classDivision")?.Label;
        yield return $"Group by: {grouping ?? "No grouping"}";
    }

    public static IReadOnlyList<string> Filters(FinanceReportPreviewDto data, FinanceReportPdfScope? scope)
    {
        if (data.Outstanding is { } outstanding)
            return outstanding.AppliedFilters;

        List<string> labels = scope?.AppliedFilters.ToList() ?? [];
        var filters = data.NormalizedFilters;
        Add(labels, "Month", (filters.Months ?? []).Select(CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName));
        Add(labels, "Payer", [filters.PayerSearch]);
        Add(labels, "Installment contains", [filters.Installment]);
        Add(labels, "Payment method", [filters.PaymentMethod switch
        {
            "DemandDraft" => "Demand draft",
            "BankTransfer" => "Bank transfer",
            "CreditCard" => "Credit card",
            "DebitCard" => "Debit card",
            _ => filters.PaymentMethod
        }]);
        Add(labels, "Collector", [filters.Collector]);
        Add(labels, "Bank", [filters.Bank]);
        Add(labels, "Receipt number", [filters.ReceiptNumber]);
        Add(labels, "Document kind", [filters.ReceiptKind]);
        Add(labels, "Status", [filters.Status]);
        Add(labels, "Ageing bucket", [filters.AgeingBucket]);
        if (filters.FromDate is { } from && filters.ToDate is { } to)
            labels.Add($"{(filters.DateBasis == "decision" ? "Verification date" : "Date range")}: {from:dd MMM yyyy} to {to:dd MMM yyyy}");
        else if (filters.FromDate is { } start)
            labels.Add($"From {start:dd MMM yyyy}");
        else if (filters.ToDate is { } end)
            labels.Add($"Through {end:dd MMM yyyy}");
        return labels;
    }

    public static void Add(List<string> filters, string label, IEnumerable<string?> candidates)
    {
        var values = candidates.Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim()).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (values.Count > 0)
            filters.Add($"{label}: {string.Join(", ", values)}");
    }
}
