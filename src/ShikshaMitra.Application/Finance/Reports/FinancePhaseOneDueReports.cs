using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Finance.Reports;

public class FinancePhaseOneDueReports(
    IDueFeeRepository dues,
    IRepository<FeeHead, Guid> heads,
    IRepository<Standard, Guid> standards,
    IRepository<Division, Guid> divisions,
    IRepository<FeeCollectionDueFeeAllocation, Guid> allocations,
    IRepository<FeeRecordMetadata, Guid> collections,
    FinanceReportPayerQueryService payers,
    IAsyncQueryableExecuter queries) : ITransientDependency
{
    public async Task<FinanceReportPreviewDto> BuildAsync(FinanceReportRequestDto request,
        FinanceReportPreviewDto payload, FinanceReportExecutionScope scope, bool exportAllRows)
    {
        var filters = request.Filters;
        var yearId = filters.AcademicYearIds!.Single();
        var payerRows = await payers.GetPayersAsync(filters, scope, useHistoricalPlacement: true);
        if (request.ReportType == FinanceReportTypes.StudentStatement)
            payerRows = SelectStatementPayers(payerRows, filters);

        var payerMap = payerRows.ToDictionary(p => p.Key);
        var studentIds = payerRows.Where(p => !p.FinanceFeeAccountId.HasValue && p.StudentId.HasValue)
            .Select(p => p.StudentId!.Value).ToArray();
        var accountIds = payerRows.Where(p => p.FinanceFeeAccountId.HasValue)
            .Select(p => p.FinanceFeeAccountId!.Value).ToArray();
        var headIds = filters.FeeHeadIds?.ToArray() ?? [];
        var headQuery = (await heads.GetQueryableAsync()).Where(h => h.TenantId == scope.TenantId &&
            h.AcademicYearId == yearId && (headIds.Length == 0 || Enumerable.Contains(headIds, h.Id)));
        var feeHeads = await queries.ToListAsync(headQuery.Select(head => new { head.Id, head.Name }));
        var headMap = feeHeads.ToDictionary(h => h.Id, h => h.Name);
        var selectedHeadIds = headMap.Keys.ToArray();
        var dueQuery = (await dues.GetQueryableAsync()).Where(d => d.TenantId == scope.TenantId &&
            Enumerable.Contains(selectedHeadIds, d.FeeHeadId) &&
            ((d.FinanceFeeAccountId.HasValue && Enumerable.Contains(accountIds, d.FinanceFeeAccountId.Value)) ||
             (!d.FinanceFeeAccountId.HasValue && d.StudentId.HasValue && Enumerable.Contains(studentIds, d.StudentId.Value))));
        if (request.ReportType == FinanceReportTypes.OutstandingFees)
            dueQuery = dueQuery.Where(due => due.OutstandingAmount > 0);
        var dueRows = await queries.ToListAsync(dueQuery);
        var today = DateTimeOffset.UtcNow.ToOffset(FinancePhaseOneReportRows.SchoolOffset).Date;
        var classIds = payerRows.Where(p => p.StandardId.HasValue).Select(p => p.StandardId!.Value).Distinct().ToArray();
        var divisionIds = payerRows.Where(p => p.DivisionId.HasValue).Select(p => p.DivisionId!.Value).Distinct().ToArray();
        var classNames = (await standards.GetQueryableAsync()).Where(standard => Enumerable.Contains(classIds, standard.Id))
            .Select(standard => new { standard.Id, standard.Name, IsClass = true });
        var divisionNames = (await divisions.GetQueryableAsync()).Where(division => Enumerable.Contains(divisionIds, division.Id))
            .Select(division => new { division.Id, division.Name, IsClass = false });
        var names = await queries.ToListAsync(classNames.Concat(divisionNames));
        var classMap = names.Where(name => name.IsClass).ToDictionary(name => name.Id, name => name.Name);
        var divisionMap = names.Where(name => !name.IsClass).ToDictionary(name => name.Id, name => name.Name);
        var lines = dueRows.Select(d =>
        {
            var payer = payerMap[FinanceReportPayerKey.From(d.StudentId, d.FinanceFeeAccountId)];
            return new DueLine(d, payer, headMap[d.FeeHeadId], classMap.GetValueOrDefault(payer.StandardId ?? Guid.Empty),
                divisionMap.GetValueOrDefault(payer.DivisionId ?? Guid.Empty));
        });
        if (filters.FromDate is { } from && filters.ToDate is { } to)
            lines = lines.Where(line => line.ReportDemandDate >= from.Date && line.ReportDemandDate <= to.Date);
        var matchingLines = lines.ToList();

        var rows = new FinancePhaseOneReportRows(payload);
        var evidence = request.ReportType == FinanceReportTypes.FeeDemandSummary
            ? new Dictionary<Guid, DuePaymentEvidence>() : await GetEvidenceAsync(
                matchingLines.Select(line => line.Due.Id).ToArray(), scope.TenantId, yearId,
                pendingOnly: request.ReportType == FinanceReportTypes.OutstandingFees);
        switch (request.ReportType)
        {
            case FinanceReportTypes.FeeDemandSummary:
                WriteSummary(rows, matchingLines, today, filters.GroupBy);
                break;
            case FinanceReportTypes.OutstandingFees:
                WriteOutstanding(rows, payload, matchingLines, evidence, today, filters, scope.OutstandingReport, headMap);
                break;
            default:
                WriteStatement(rows, matchingLines, evidence, today, filters);
                break;
        }
        return rows.Finish(request, exportAllRows);
    }

    private async Task<Dictionary<Guid, DuePaymentEvidence>> GetEvidenceAsync(
        Guid[] dueIds, Guid? tenantId, Guid yearId, bool pendingOnly)
    {
        if (dueIds.Length == 0)
            return [];
        var rows = await queries.ToListAsync(
            from allocation in await allocations.GetQueryableAsync()
            join collection in await collections.GetQueryableAsync() on allocation.FeeRecordMetadataId equals collection.Id
            where allocation.TenantId == tenantId && collection.TenantId == tenantId &&
                collection.AcademicYearId == yearId && Enumerable.Contains(dueIds, allocation.DueFeeId) &&
                (!pendingOnly || collection.Status == FeeCollectionStatus.InReconciliation)
            select new { allocation.DueFeeId, allocation.Amount, collection.Status, collection.Id });
        return rows.GroupBy(row => row.DueFeeId).ToDictionary(group => group.Key, group => new DuePaymentEvidence(
            group.Where(row => row.Status == FeeCollectionStatus.InReconciliation).Sum(row => row.Amount),
            group.Where(row => row.Status == FeeCollectionStatus.Reversed).Sum(row => (decimal)row.Amount),
            string.Join(", ", group.Select(row => row.Id).Distinct().Order())));
    }

    private static List<FinanceReportPayer> SelectStatementPayers(List<FinanceReportPayer> payers, FinanceReportFilterDto filters)
    {
        var search = filters.PayerSearch?.Trim();
        var matches = payers.Where(p => filters.StudentId.HasValue ? p.StudentId == filters.StudentId :
            p.StudentId?.ToString() == search || p.FinanceFeeAccountId?.ToString() == search ||
            p.GrNo?.ToString() == search || string.Equals(p.DisplayName, search, StringComparison.OrdinalIgnoreCase)).ToList();
        var identities = matches.Select(p => p.StudentId ?? p.FinanceFeeAccountId).Distinct().Count();
        if (identities > 1)
            throw new BusinessException(FinanceReportRequestGuard.InvalidRequest)
                .WithData("Field", "PayerSearch").WithData("Reason", "More than one payer matches. Use an admission number or payer ID.");
        return matches;
    }

    private static void WriteSummary(FinancePhaseOneReportRows rows, IEnumerable<DueLine> lines, DateTime today, string? groupBy)
    {
        rows.Define(("Class", "Class", null), ("Division", "Division", null), ("FeeHead", "Fee head", null),
            ("Students", "Students", "number"), ("Applicants", "Unlinked applicant accounts", "number"),
            ("Original", "Original demand (INR)", "money"), ("Concession", "Concessions (INR)", "money"),
            ("Credit", "Adjustment credits (INR)", "money"), ("Net", "Net demand (INR)", "money"),
            ("Applied", "Applied payments (INR)", "money"), ("Outstanding", "Outstanding (INR)", "money"),
            ("Overdue", "Overdue (INR)", "money"), ("Future", "Future unpaid (INR)", "money"),
            ("Rate", "Collection rate (%)", "number"), ("BalanceDate", "Balance date (IST)", null));
        foreach (var group in lines.GroupBy(l => groupBy == "feeHead"
                     ? (ClassId: (Guid?)null, DivisionId: (Guid?)null, FeeHeadId: (Guid?)l.Due.FeeHeadId)
                     : (ClassId: l.Payer.StandardId, DivisionId: l.Payer.DivisionId, FeeHeadId: (Guid?)null))
                 .OrderBy(g => g.First().Class).ThenBy(g => g.First().Division).ThenBy(g => g.First().FeeHead)
                 .ThenBy(g => g.Key.Item1).ThenBy(g => g.Key.Item2).ThenBy(g => g.Key.Item3))
        {
            var first = group.First();
            var net = group.Sum(l => l.Due.NetPayableAmount);
            var applied = group.Sum(l => l.Due.AppliedPaymentAmount);
            rows.Add(groupBy == "feeHead" ? null : first.Class, groupBy == "feeHead" ? null : first.Division,
                groupBy == "feeHead" ? first.FeeHead : null,
                group.Select(l => l.Payer.StudentId).OfType<Guid>().Distinct().Count(),
                group.Where(l => !l.Payer.StudentId.HasValue).Select(l => l.Payer.FinanceFeeAccountId).Distinct().Count(),
                group.Sum(l => l.Due.OriginalAmount), group.Sum(l => l.Due.ConcessionAmount),
                group.Sum(l => l.Due.AdjustmentCreditAmount), net, applied, group.Sum(l => l.Due.OutstandingAmount),
                group.Where(l => l.DaysOverdue(today) > 0).Sum(l => l.Due.OutstandingAmount),
                group.Where(l => !l.Due.IsBillGeneratedOn(today) || l.DueDate > today).Sum(l => l.Due.OutstandingAmount),
                net > 0 ? decimal.Round(applied * 100m / net, 2) : null, today);
        }
    }

    private static void WriteOutstanding(FinancePhaseOneReportRows rows, FinanceReportPreviewDto payload,
        IEnumerable<DueLine> lines, Dictionary<Guid, DuePaymentEvidence> evidence, DateTime today,
        FinanceReportFilterDto filters, FinanceOutstandingReportScope? scope, Dictionary<Guid, string> feeHeads)
    {
        rows.Define(("Student", "Payer", null), ("GRNo", "Admission / GR no.", null), ("Class", "Class", null),
            ("Division", "Division", null), ("FeeHead", "Fee head", null), ("Installment", "Installment", null),
            ("DemandDate", "Demand date", null), ("DueDate", "Due date", null), ("Net", "Net payable (INR)", "money"),
            ("Applied", "Applied payment (INR)", "money"), ("Outstanding", "Outstanding principal (INR)", "money"),
            ("DaysOverdue", "Days overdue", "number"), ("AgeingBucket", "Ageing bucket", null),
            ("Status", "Fee status", null), ("BalanceDate", "Balance date (IST)", null));
        var matches = new List<OutstandingLine>();
        foreach (var line in lines.Where(l => l.Due.OutstandingAmount > 0))
        {
            var days = line.DaysOverdue(today);
            var bucket = line.DueDate.HasValue ? FinancePhaseOneReportRows.AgeingBucket(days) : "No due date";
            var status = !line.Due.IsBillGeneratedOn(today) ? "Future" :
                DueFeeCollectionStatusResolver.Resolve(line.Due, today, evidence.GetValueOrDefault(line.Due.Id)?.Pending ?? 0).ToString();
            if (!FinancePhaseOneReportRows.Matches(line.Installment, filters.Installment) ||
                (!string.IsNullOrWhiteSpace(filters.AgeingBucket) && filters.AgeingBucket != bucket) ||
                (!string.IsNullOrWhiteSpace(filters.Status) && filters.Status != status))
                continue;
            matches.Add(new OutstandingLine(line, days, bucket, status));
        }

        var hierarchy = scope?.Hierarchy ?? [];
        var organizations = hierarchy.DistinctBy(row => row.StageId).ToDictionary(row => row.StageId, row => row.StageName);
        var placement = hierarchy.ToDictionary(row => row.StandardId);
        var grouping = filters.GroupBy switch
        {
            "classDivision" => "Class → Division",
            "organizationClassDivision" => "Organization → Class → Division",
            "feeHead" => "Fee head",
            _ => "No grouping"
        };
        Func<OutstandingLine, (Guid? Id, string Label)>[] levels = filters.GroupBy switch
        {
            "feeHead" => [item => (item.Line.Due.FeeHeadId, $"Fee head: {item.Line.FeeHead}")],
            "organizationClassDivision" => [OrganizationGroup, ClassGroup, DivisionGroup],
            "classDivision" => [ClassGroup, DivisionGroup],
            _ => []
        };
        var sorted = matches.OrderBy(item => item.Line.DueDate).ThenBy(item => item.Line.Payer.DisplayName)
            .ThenBy(item => item.Line.Due.Id).ToList();
        var nextRow = 0;
        var groups = WriteGroups(sorted, 0);
        payload.Outstanding = new FinanceOutstandingReportDto(scope?.AcademicYear ?? "", DateOnly.FromDateTime(today),
            grouping, OutstandingFilters(filters, hierarchy, feeHeads), groups, Total(matches));
        (Guid?, string) OrganizationGroup(OutstandingLine item)
        {
            var payer = item.Line.Payer;
            var id = payer.OrganizationId ?? placement.GetValueOrDefault(payer.StandardId ?? Guid.Empty)?.StageId;
            return (id, $"Organization: {organizations.GetValueOrDefault(id ?? Guid.Empty) ?? "Unassigned"}");
        }

        static (Guid?, string) ClassGroup(OutstandingLine item) =>
            (item.Line.Payer.StandardId, $"Class: {item.Line.Class ?? "Unassigned"}");

        static (Guid?, string) DivisionGroup(OutstandingLine item) =>
            (item.Line.Payer.DivisionId, $"Division: {item.Line.Division ?? "Unassigned"}");

        List<FinanceOutstandingGroupDto> WriteGroups(List<OutstandingLine> items, int level)
        {
            if (level == levels.Length)
            {
                foreach (var item in items)
                {
                    var line = item.Line;
                    rows.Add(line.Payer.DisplayName, line.Payer.GrNo, line.Class, line.Division, line.FeeHead, line.Installment,
                        line.Due.DemandDate, line.DueDate, line.Due.NetPayableAmount, line.Due.AppliedPaymentAmount,
                        line.Due.OutstandingAmount, item.Days, item.Bucket, item.Status, today);
                }
                nextRow += items.Count;
                return [];
            }

            var result = new List<FinanceOutstandingGroupDto>();
            foreach (var group in items.GroupBy(item => levels[level](item).Id)
                .OrderBy(group => levels[level](group.First()).Label).ThenBy(group => group.Key))
            {
                var groupRows = group.ToList();
                var label = levels[level](groupRows[0]).Label;
                var start = nextRow;
                var children = WriteGroups(groupRows, level + 1);
                result.Add(new(label, start, groupRows.Count, Total(groupRows), children));
            }
            return result;
        }
    }

    private static FinanceOutstandingTotalsDto Total(List<OutstandingLine> items) => new(
        items.Sum(item => item.Line.Due.NetPayableAmount),
        items.Sum(item => item.Line.Due.AppliedPaymentAmount),
        items.Sum(item => item.Line.Due.OutstandingAmount));

    private static List<string> OutstandingFilters(FinanceReportFilterDto filters,
        List<FinanceReportHierarchyOption> hierarchy, Dictionary<Guid, string> feeHeads)
    {
        var result = new List<string>();
        Add("Board", hierarchy.Where(row => row.BoardId == filters.BoardId).Select(row => row.BoardName));
        Add("Medium", hierarchy.Where(row => row.MediumId == filters.MediumId).Select(row => row.MediumName));
        Add("Organization", hierarchy.Where(row => filters.OrganizationIds?.Contains(row.StageId) == true).Select(row => row.StageName));
        Add("Class", hierarchy.Where(row => filters.ClassIds?.Contains(row.StandardId) == true).Select(row => row.StandardName));
        Add("Division", hierarchy.SelectMany(row => row.Divisions)
            .Where(division => filters.DivisionIds?.Contains(division.Id) == true).Select(division => division.Name));
        if (filters.FeeHeadIds is { Count: > 0 })
            Add("Fee head", filters.FeeHeadIds.Select(id => feeHeads.GetValueOrDefault(id) ?? "Unavailable fee head"));
        Add("Installment contains", [filters.Installment]);
        Add("Ageing bucket", [filters.AgeingBucket]);
        Add("Fee status", [filters.Status]);
        if (filters.FromDate is { } from && filters.ToDate is { } to)
            Add("Demand date", [$"{from:yyyy-MM-dd} to {to:yyyy-MM-dd}"]);
        return result;

        void Add(string label, IEnumerable<string?> values)
        {
            var text = string.Join(", ", values.Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!.Trim()).Distinct().Order());
            if (text.Length > 0)
                result.Add($"{label}: {text}");
        }
    }

    private static void WriteStatement(FinancePhaseOneReportRows rows, IEnumerable<DueLine> lines,
        Dictionary<Guid, DuePaymentEvidence> evidence, DateTime today, FinanceReportFilterDto filters)
    {
        rows.Define(("Payer", "Payer", null), ("GRNo", "Admission / GR no.", null), ("Class", "Class", null),
            ("Division", "Division", null), ("Date", "Demand date", null), ("DueDate", "Due date", null),
            ("Type", "Entry type", null), ("Installment", "Installment", null), ("FeeHead", "Fee head", null),
            ("Reference", "Due reference", null), ("Collections", "Collection references", null),
            ("Original", "Original demand (INR)", "money"),
            ("Concession", "Concession (INR)", "money"), ("Credit", "Adjustment credit (INR)", "money"),
            ("Paid", "Recorded payment (INR)", "money"), ("Refund", "Processed refund (INR)", "money"),
            ("Reversal", "Payment reversals (INR)", "money"),
            ("Outstanding", "Outstanding principal (INR)", "money"), ("Overpayment", "Overpayment (INR)", "money"),
            ("BalanceDate", "Balance date (IST)", null));
        foreach (var line in lines.OrderBy(l => l.ReportDemandDate).ThenBy(l => l.DueDate).ThenBy(l => l.Due.Id))
        {
            var due = line.Due;
            var payment = evidence.GetValueOrDefault(due.Id);
            var row = rows.Add(line.Payer.DisplayName, line.Payer.GrNo, line.Class, line.Division, due.DemandDate, line.DueDate,
                "Fee installment", line.Installment, line.FeeHead, due.Id, payment?.CollectionReferences, due.OriginalAmount,
                due.ConcessionAmount, due.AdjustmentCreditAmount, due.PaidAmount, due.RefundedAmount,
                payment?.Reversed ?? 0, due.OutstandingAmount,
                due.OverpaymentAmount, today);
            if (filters.GroupBy == "feeHead")
                FinanceReportGrouping.Stamp(row, "FeeHead", due.FeeHeadId.ToString());
        }
    }

    private sealed record DuePaymentEvidence(double Pending, decimal Reversed, string CollectionReferences);

    private sealed record OutstandingLine(DueLine Line, int Days, string Bucket, string Status);

    private sealed record DueLine(DueFee Due, FinanceReportPayer Payer, string FeeHead, string? Class, string? Division)
    {
        public DateTime? DueDate => (Due.ScheduleDueDate ?? Due.DueDate)?.Date;
        public DateTime? ReportDemandDate => Due.DemandDate?.Date ?? DueDate;
        public string Installment => Due.GetDisplayInstallmentLabel();
        public int DaysOverdue(DateTime today) =>
            Due.OutstandingAmount > 0 && Due.IsBillGeneratedOn(today) && DueDate.HasValue
                ? Math.Max(0, (today - DueDate.Value).Days) : 0;
    }
}
