using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Accounts;
using ShikshaMitra.Finance.Dashboard;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.FeeAdjustment;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Aggregates;
using ShikshaMitra.Finance.Fees.FeeCollection;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.Collections;

public partial class FeeCollectionSummaryQueryService
{
    internal async Task<FinanceDashboardBalancesDto> ReadDashboardBalancesAsync(Guid yearId, bool canViewCharges,
        CancellationToken cancellationToken, DateOnly? from, DateOnly? to, FinanceDashboardFilter? filter = null,
        bool includeAging = false, bool includeDetails = false, bool canViewConcessions = false,
        bool canViewAdjustments = false)
    {
        var scope = LazyServiceProvider.LazyGetRequiredService<FinanceDashboardPayerScope>();
        var payers = await scope.FilterAsync(await scope.ReadAsync(yearId, cancellationToken), yearId, filter);
        var yearHeads = (await feeHeadRepository.GetQueryableAsync())
            .Where(head => head.TenantId == CurrentTenant.Id && head.AcademicYearId == yearId).Select(head => head.Id);
        var allDues = (await dueFeeRepository.GetQueryableAsync())
            .Where(due => due.TenantId == CurrentTenant.Id && yearHeads.Contains(due.FeeHeadId));
        var dues = allDues.Where(due => due.OutstandingAmount > 0);
        (DateTime StartUtc, DateTime EndUtc)? chargePeriod = null;
        if (from.HasValue && to.HasValue)
        {
            var firstDueDate = from.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var afterLastDueDate = to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            dues = dues.Where(due => (due.ScheduleDueDate ?? due.DueDate) >= firstDueDate &&
                (due.ScheduleDueDate ?? due.DueDate) < afterLastDueDate);
            chargePeriod = AccountsRegisterPeriod.Resolve(firstDueDate, afterLastDueDate.AddDays(-1), null, null);
        }
        var schoolDate = clock.Now.ToUniversalTime().AddMinutes(330).Date;
        var thirtyDaysAgo = schoolDate.AddDays(-30);
        var sixtyDaysAgo = schoolDate.AddDays(-60);
        var ninetyDaysAgo = schoolDate.AddDays(-90);
        var overdueIds = dues.Where(DueFeeCollectionStatusResolver.OverdueOn(schoolDate)).Select(due => due.Id);
        var legacy = from due in dues
            join placement in payers.Placements on due.StudentId equals (Guid?)placement.StudentId
            where !due.FinanceFeeAccountId.HasValue
            select new { placement.ClassId, due.StudentId, due.OutstandingAmount,
                EffectiveDueDate = due.ScheduleDueDate ?? due.DueDate, Overdue = overdueIds.Contains(due.Id) };
        var owned = from due in dues
            join account in payers.Accounts on due.FinanceFeeAccountId equals (Guid?)account.Id
            select new { ClassId = (Guid?)account.StandardId, account.StudentId, due.OutstandingAmount,
                EffectiveDueDate = due.ScheduleDueDate ?? due.DueDate, Overdue = overdueIds.Contains(due.Id) };
        var groupedBalances = legacy.Concat(owned).GroupBy(row => new
        {
            row.ClassId,
            row.StudentId,
            AgingMinimumDays = !includeAging || !row.Overdue ? 0 :
                row.EffectiveDueDate >= thirtyDaysAgo ? 1 :
                row.EffectiveDueDate >= sixtyDaysAgo ? 31 :
                row.EffectiveDueDate >= ninetyDaysAgo ? 61 : 91
        });
        var balances = await AsyncExecuter.ToListAsync(groupedBalances
            .Select(group => new FinanceDashboardBalanceProjection.PayerBalance(group.Key.ClassId, group.Key.StudentId,
                group.Sum(row => row.OutstandingAmount), group.Sum(row => row.Overdue ? row.OutstandingAmount : 0m),
                group.Key.AgingMinimumDays)),
            cancellationToken);

        FinanceDashboardBalanceProjection.ClassCharges[]? charges = null;
        if (canViewCharges)
        {
            var placements = await AsyncExecuter.ToListAsync(payers.Placements, cancellationToken);
            var pending = await BuildChargeAggregatesByStudentAsync(placements.Select(row => row.StudentId).ToList(),
                yearId, cancellationToken, chargePeriod);
            charges = placements.GroupBy(row => row.ClassId)
                .Select(group => new FinanceDashboardBalanceProjection.ClassCharges(group.Key,
                    group.Sum(row => pending[row.StudentId].PendingCharges)))
                .Where(row => row.Outstanding > 0)
                .ToArray();
        }

        var classIds = balances.Select(row => row.ClassId)
            .Concat(charges?.Select(row => row.ClassId) ?? []).OfType<Guid>().Distinct().ToArray();
        var classes = await AsyncExecuter.ToListAsync((await standardRepository.GetQueryableAsync())
            .Where(row => row.TenantId == CurrentTenant.Id && Enumerable.Contains(classIds, row.Id) &&
                row.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == yearId)
            .Select(row => new FinanceDashboardBalanceProjection.ClassContext(row.Id, row.Name,
                row.EducationMediumStage.EducationMedium.EducationBoardId, row.EducationMediumStage.EducationMediumId,
                row.EducationMediumStage.EducationMedium.EducationBoard.Name + " / " + row.EducationMediumStage.EducationMedium.Name)),
            cancellationToken);
        var result = FinanceDashboardBalanceProjection.Build(balances, charges, classes, includeAging);
        if (!includeDetails) return result;

        // Retain settled obligations in the annual demand and applied principal read model.
        // The domain properties include credits, reversals and transfers; no UI recomputation is required.
        var legacyDetails = from due in allDues
            join placement in payers.Placements on due.StudentId equals (Guid?)placement.StudentId
            where !due.FinanceFeeAccountId.HasValue
            select new { placement.ClassId, StudentId = (Guid?)placement.StudentId, Due = due };
        var accountDetails = from due in allDues
            join account in payers.Accounts on due.FinanceFeeAccountId equals (Guid?)account.Id
            select new { ClassId = (Guid?)account.StandardId, StudentId = account.StudentId, Due = due };
        var detailRows = await AsyncExecuter.ToListAsync(legacyDetails.Concat(accountDetails), cancellationToken);
        var principal = detailRows.Select(row => row.Due).ToList();
        var detailedClassIds = detailRows.Select(row => row.ClassId).OfType<Guid>().Distinct().ToArray();
        var detailedClasses = await AsyncExecuter.ToListAsync((await standardRepository.GetQueryableAsync())
            .Where(row => row.TenantId == CurrentTenant.Id && Enumerable.Contains(detailedClassIds, row.Id) &&
                row.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == yearId)
            .Select(row => new FinanceDashboardBalanceProjection.ClassContext(row.Id, row.Name,
                row.EducationMediumStage.EducationMedium.EducationBoardId, row.EducationMediumStage.EducationMediumId,
                row.EducationMediumStage.EducationMedium.EducationBoard.Name + " / " + row.EducationMediumStage.EducationMedium.Name)), cancellationToken);
        var contexts = detailedClasses.ToDictionary(row => row.Id);
        var heads = await AsyncExecuter.ToListAsync((await feeHeadRepository.GetQueryableAsync())
            .Where(head => head.TenantId == CurrentTenant.Id && head.AcademicYearId == yearId)
            .Select(head => new { head.Id, head.Name }), cancellationToken);
        var names = heads.ToDictionary(head => head.Id, head => head.Name);
        var isOverdue = DueFeeCollectionStatusResolver.OverdueOn(schoolDate).Compile();
        FinanceDashboardFeeGroupDto DetailGroup(System.Collections.Generic.IEnumerable<DueFee> group,
            Guid? classId, Guid? boardId, Guid? mediumId, string name, string? boardMedium)
        {
            var rows = group.ToList();
            return new(classId, boardId, mediumId, name, boardMedium, rows.Sum(row => row.NetPayableAmount),
                rows.Sum(row => row.AppliedPaymentAmount), rows.Sum(row => row.OutstandingAmount),
                rows.Where(isOverdue).Sum(row => row.OutstandingAmount));
        }
        var classGroups = detailRows.GroupBy(row => row.ClassId).Select(group =>
        {
            var context = group.Key.HasValue ? contexts.GetValueOrDefault(group.Key.Value) : null;
            return DetailGroup(group.Select(row => row.Due), context?.Id, context?.BoardId, context?.MediumId,
                context?.Name ?? "Unassigned class", context?.BoardMedium);
        }).OrderBy(row => row.Name).ToArray();
        var feeGroups = principal.GroupBy(row => row.FeeHeadId).Select(group =>
            DetailGroup(group, null, null, null, names.GetValueOrDefault(group.Key, "Fee head"), null))
            .OrderBy(row => row.Name).ToArray();
        // Undated installments remain in annual, class and fee-head totals without a calendar month.
        var monthGroups = principal.Where(row => row.ScheduleDueDate.HasValue || row.DueDate.HasValue)
            .GroupBy(row => (row.ScheduleDueDate ?? row.DueDate)!.Value.ToString("yyyy-MM"))
            .OrderBy(group => group.Key).Select(group => DetailGroup(group, null, null, null, group.Key, null)).ToArray();

        var studentIds = payers.Placements.Select(row => row.StudentId);
        decimal? postedCharges = null;
        decimal? pendingCharges = null;
        decimal? pendingConcessions = null;
        decimal? pendingAdjustments = null;
        decimal? appliedConcessions = null;
        decimal? appliedAdjustments = null;
        var waiverRepository = LazyServiceProvider.LazyGetRequiredService<IReadOnlyRepository<LateFeeWaiverApplication, Guid>>();
        var lateWaivers = await AsyncExecuter.SumAsync((await waiverRepository.GetQueryableAsync())
            .Where(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId &&
                studentIds.Contains(row.StudentId) && row.Status == LateFeeWaiverStatus.Applied),
            row => row.EffectiveAmount, cancellationToken);
        var appliedWaivers = lateWaivers;
        var pendingWaivers = await AsyncExecuter.SumAsync((await waiverRepository.GetQueryableAsync())
            .Where(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId &&
                studentIds.Contains(row.StudentId) && row.Status == LateFeeWaiverStatus.PendingApproval),
            row => row.RequestedAmount, cancellationToken);
        if (canViewCharges)
        {
            var chargeStudents = await financeScopeAccessService.GetRequestScopedStudentIdsQueryAsync(yearId,
                ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.View);
            postedCharges = await AsyncExecuter.SumAsync((await chargeRepository.GetQueryableAsync())
                .Where(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId &&
                    row.StudentId.HasValue && studentIds.Contains(row.StudentId.Value) && chargeStudents.Contains(row.StudentId.Value) &&
                    row.Status == ChargeStatus.Approved), row => row.Amount, cancellationToken);
            pendingCharges = await AsyncExecuter.SumAsync((await chargeRepository.GetQueryableAsync())
                .Where(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId &&
                    row.StudentId.HasValue && studentIds.Contains(row.StudentId.Value) && chargeStudents.Contains(row.StudentId.Value) &&
                    row.Status == ChargeStatus.Pending), row => row.Amount, cancellationToken);
            appliedWaivers += await AsyncExecuter.SumAsync((await chargeWaiverRepository.GetQueryableAsync())
                .Where(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId && row.StudentId.HasValue &&
                    studentIds.Contains(row.StudentId.Value) && chargeStudents.Contains(row.StudentId.Value)),
                row => row.EffectiveAmount, cancellationToken);
        }
        if (canViewConcessions)
        {
            var concessionStudents = await financeScopeAccessService.GetRequestScopedStudentIdsQueryAsync(yearId,
                ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View);
            var visibleStudents = (await AsyncExecuter.ToListAsync(concessionStudents.Where(id => studentIds.Contains(id)), cancellationToken)).ToHashSet();
            appliedConcessions = detailRows.Where(row => row.StudentId.HasValue && visibleStudents.Contains(row.StudentId.Value)).Sum(row => row.Due.ConcessionAmount);
            pendingConcessions = await AsyncExecuter.SumAsync((await concessionRequestRepository.GetQueryableAsync())
                .Where(row => row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId &&
                    studentIds.Contains(row.StudentId) && concessionStudents.Contains(row.StudentId) && row.Status == ConcessionRequestStatus.Pending)
                .SelectMany(row => row.ConcessionFeeHeadMappings), row => row.FeeHeadConcessionAmount, cancellationToken);
        }
        if (canViewAdjustments)
        {
            var adjustmentStudents = await financeScopeAccessService.GetRequestScopedStudentIdsQueryAsync(yearId,
                ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.View);
            var visibleStudents = (await AsyncExecuter.ToListAsync(adjustmentStudents.Where(id => studentIds.Contains(id)), cancellationToken)).ToHashSet();
            appliedAdjustments = detailRows.Where(row => row.StudentId.HasValue && visibleStudents.Contains(row.StudentId.Value)).Sum(row => row.Due.AdjustmentCreditAmount);
            var adjustmentRepository = LazyServiceProvider.LazyGetRequiredService<IReadOnlyRepository<FeeAdjustmentRequest, Guid>>();
            var requests = (await adjustmentRepository.GetQueryableAsync()).Where(row =>
                row.TenantId == CurrentTenant.Id && row.AcademicYearId == yearId && studentIds.Contains(row.StudentId) &&
                adjustmentStudents.Contains(row.StudentId) && row.Status == FeeAdjustmentStatus.Pending);
            pendingAdjustments = (decimal)await AsyncExecuter.SumAsync(requests, row => row.RequestedAmount, cancellationToken);
        }
        return result with { Details = new(principal.Sum(row => row.NetPayableAmount),
            principal.Sum(row => row.AppliedPaymentAmount), classGroups, feeGroups,
            appliedConcessions, appliedAdjustments,
            postedCharges, appliedWaivers, pendingConcessions, pendingAdjustments, pendingCharges, pendingWaivers, monthGroups) };
    }
}
