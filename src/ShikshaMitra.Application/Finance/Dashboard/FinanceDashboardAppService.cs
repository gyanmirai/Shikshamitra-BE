using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Accounts;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.FeeAdjustment;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.Finance.Fees.FeeRefund.Repositories;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Validation;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance;

namespace ShikshaMitra.Finance.Dashboard;

[RemoteService(false)]
[Authorize(ShikshaMitraSubModulePermissions.FinanceDashboard)]
public class FinanceDashboardAppService(
    FinanceScopeAccessService financeScope,
    FeeCollectionSummaryQueryService balances,
    FinanceDashboardActivityReader activity,
    ChargeAppService charges,
    ConcessionRequestAppService concessions,
    FeeRefundAppService refunds,
    FeeAdjustmentAppService adjustments,
    IFeeRefundRepository refundRepository,
    IAcademicYearRepository years,
    IFinanceAcademicScopeAccessService userScope,
    FinanceDashboardPayerScope payerScope,
    IPermissionChecker permissionChecker) : ApplicationService, IFinanceDashboardAppService
{
    private static readonly string[] BalancePermissions =
        [Permissions.Fees_FeeCollections.View, Permissions.Fees_Charges.View];
    private static readonly string[] OverviewPermissions =
    [
        ..BalancePermissions,
        Permissions.Fees_Charges.Approve, Permissions.Fees_Charges.Reject,
        Permissions.Fees_Concession.View, Permissions.Fees_Concession.Approve, Permissions.Fees_Concession.Reject,
        Permissions.Fees_Refund.View, Permissions.Fees_Refund.Process, Permissions.Fees_Refund.Approve, Permissions.Fees_Refund.Reject,
        Permissions.Fees_Adjustment.View, Permissions.Fees_Adjustment.Approve, Permissions.Fees_Adjustment.Reject
    ];
    private static readonly string[] ActivityPermissions =
        [Permissions.Fees_FeeCollections.View, Permissions.Accounts_IncomeTracking.View, Permissions.Accounts_ExpenseTracking.View];
    private static readonly string[] RoleActivityPermissions = [..ActivityPermissions, Permissions.Fees_Refund.View];

    public async Task<FinanceDashboardOverviewDto> GetOverviewAsync(Guid academicYearId, DateOnly? from = null,
        DateOnly? to = null, CancellationToken cancellationToken = default, FinanceDashboardFilter? filter = null, bool roleView = false, bool includeDetails = false)
    {
        await EnsureYearAsync(academicYearId);
        if (from.HasValue != to.HasValue)
            throw InvalidPeriod();

        (DateTime StartUtc, DateTime EndUtc)? period = null;
        if (from.HasValue && to.HasValue)
        {
            await ValidatePeriodAsync(academicYearId, from.Value, to.Value, cancellationToken);
            period = AccountsRegisterPeriod.Resolve(from.Value.ToDateTime(TimeOnly.MinValue),
                to.Value.ToDateTime(TimeOnly.MinValue), null, null);
        }
        var balancesOnly = filter is { HasSelection: true } || (roleView && period.HasValue);
        var grants = await permissionChecker.IsGrantedAsync(balancesOnly && !includeDetails ? BalancePermissions : OverviewPermissions);
        var canReadCollections = CanRead(grants, Permissions.Fees_FeeCollections.View);
        var visibleBalances = canReadCollections
            ? await balances.ReadDashboardBalancesAsync(academicYearId,
                CanRead(grants, Permissions.Fees_Charges.View), cancellationToken, from, to, filter,
                includeAging: roleView && !period.HasValue, includeDetails: includeDetails && !period.HasValue,
                canViewConcessions: CanRead(grants, Permissions.Fees_Concession.View),
                canViewAdjustments: CanRead(grants, Permissions.Fees_Adjustment.View))
            : null;

        if (balancesOnly)
            return new(visibleBalances, [], null);

        var legacyAdminView = !roleView && (await userScope.GetCurrentUserScopeAsync()).IsAdmin;
        var work = new List<FinanceDashboardWorkDto>();
        var canReadConcessions = CanRead(grants, Permissions.Fees_Concession.View);
        var concessionCounts = await concessions.CountDashboardConcessionsAsync(academicYearId,
            includePending: legacyAdminView && canReadConcessions,
            includeReviewable: canReadConcessions &&
                (CanRead(grants, Permissions.Fees_Concession.Approve) || CanRead(grants, Permissions.Fees_Concession.Reject)),
            period, cancellationToken);
        if (concessionCounts.Pending is { } pendingConcessions)
            work.Add(new("concessionReview", pendingConcessions));

        FinanceDashboardWorkDto? awaitingPayment = null;
        var canReadRefunds = CanRead(grants, Permissions.Fees_Refund.View);
        var canSeePayouts = legacyAdminView || canReadRefunds && CanRead(grants, Permissions.Fees_Refund.Process);
        if (canReadRefunds && canSeePayouts)
        {
            var visibleIds = legacyAdminView
                ? await refunds.GetVisibleRefundRequestIdsAsync(academicYearId)
                : await refunds.GetDashboardVisibleRefundRequestIdsAsync(academicYearId);
            var query = (await refundRepository.GetQueryableAsync())
                .Where(request => request.TenantId == CurrentTenant.Id && request.AcademicYearId == academicYearId &&
                    visibleIds.Contains(request.Id) && (legacyAdminView || request.WorkflowVersion == 1) &&
                    ((legacyAdminView && (request.Status == FeeRefundStatus.Submitted || request.Status == FeeRefundStatus.UnderReview)) ||
                     (canSeePayouts && request.Status == FeeRefundStatus.Approved) ||
                     (legacyAdminView && request.Status == FeeRefundStatus.Failed)));
            var requests = await AsyncExecuter.ToListAsync(query.Select(request => new
                {
                    request.Status, request.SubmittedAt, request.CreationTime,
                    Amount = request.ApprovedAmount - request.ProcessedAmount
                }),
                cancellationToken);
            var selected = period is { } refundPeriod
                ? requests.Where(request =>
                    (request.SubmittedAt?.UtcDateTime ?? request.CreationTime) >= refundPeriod.StartUtc &&
                    (request.SubmittedAt?.UtcDateTime ?? request.CreationTime) < refundPeriod.EndUtc)
                : requests;
            var rows = selected.GroupBy(request => request.Status).Select(group => new
                { Status = group.Key, Count = group.Count(), Amount = group.Sum(request => request.Amount) }).ToList();
            var approved = rows.SingleOrDefault(row => row.Status == FeeRefundStatus.Approved);
            var failed = rows.SingleOrDefault(row => row.Status == FeeRefundStatus.Failed);
            if (legacyAdminView)
                work.Add(new("refundReview", rows.Where(row =>
                    row.Status is FeeRefundStatus.Submitted or FeeRefundStatus.UnderReview).Sum(row => row.Count)));
            if (legacyAdminView)
                work.Add(new("refundFailed", failed?.Count ?? 0, failed?.Amount ?? 0m));
            awaitingPayment = new("refundPayment", approved?.Count ?? 0, approved?.Amount ?? 0m);
            work.Add(awaitingPayment);
        }

        var academic = roleView && (canReadCollections || canReadRefunds)
            ? await payerScope.ReadAcademicOptionsAsync(academicYearId, cancellationToken)
            : default;
        return new(visibleBalances, work, awaitingPayment)
        {
            ReviewWork = await ReadReviewWorkAsync(academicYearId, grants, concessionCounts.Reviewable),
            AcademicClasses = academic.Classes,
            AcademicDivisions = academic.Divisions
        };
    }

    private async Task<IReadOnlyList<FinanceDashboardWorkDto>> ReadReviewWorkAsync(
        Guid academicYearId, MultiplePermissionGrantResult grants, int? reviewableConcessions,
        (DateTime StartUtc, DateTime EndUtc)? period = null)
    {
        var work = new List<FinanceDashboardWorkDto>();
        if (CanRead(grants, Permissions.Fees_Charges.View) &&
            (CanRead(grants, Permissions.Fees_Charges.Approve) || CanRead(grants, Permissions.Fees_Charges.Reject)))
            work.Add(new("chargeReview", await charges.CountReviewableChargesAsync(academicYearId, period)));

        if (reviewableConcessions.HasValue)
            work.Add(new("concessionReview", reviewableConcessions.Value));

        if (CanRead(grants, Permissions.Fees_Refund.View) &&
            (CanRead(grants, Permissions.Fees_Refund.Approve) || CanRead(grants, Permissions.Fees_Refund.Reject)))
            work.Add(new("refundReview", await refunds.CountReviewableRefundsAsync(academicYearId, period)));

        if (CanRead(grants, Permissions.Fees_Adjustment.View))
        {
            var canApprove = CanRead(grants, Permissions.Fees_Adjustment.Approve);
            var canReject = CanRead(grants, Permissions.Fees_Adjustment.Reject);
            if (canApprove || canReject)
                work.Add(new("adjustmentReview", await adjustments.CountReviewableAdjustmentsAsync(
                    academicYearId, canApprove, canReject, period)));
        }
        return work;
    }

    public async Task<IReadOnlyList<FinanceDashboardWorkDto>> GetChecklistAsync(Guid academicYearId,
        DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        await EnsureYearAsync(academicYearId);
        await ValidatePeriodAsync(academicYearId, from, to, cancellationToken);
        var period = AccountsRegisterPeriod.Resolve(from.ToDateTime(TimeOnly.MinValue),
            to.ToDateTime(TimeOnly.MinValue), null, null);
        var grants = await permissionChecker.IsGrantedAsync(OverviewPermissions);
        var canReviewConcessions = CanRead(grants, Permissions.Fees_Concession.View) &&
            (CanRead(grants, Permissions.Fees_Concession.Approve) || CanRead(grants, Permissions.Fees_Concession.Reject));
        var concessionsInPeriod = await concessions.CountDashboardConcessionsAsync(academicYearId,
            false, canReviewConcessions, null, cancellationToken, period);
        var work = (await ReadReviewWorkAsync(academicYearId, grants, concessionsInPeriod.Reviewable, period)).ToList();
        if (CanRead(grants, Permissions.Fees_Refund.View) && CanRead(grants, Permissions.Fees_Refund.Process))
        {
            var visible = await refunds.GetDashboardVisibleRefundRequestIdsAsync(academicYearId);
            var requests = (await refundRepository.GetQueryableAsync()).Where(request =>
                request.TenantId == CurrentTenant.Id && request.AcademicYearId == academicYearId &&
                visible.Contains(request.Id) && request.WorkflowVersion == 1 && request.Status == FeeRefundStatus.Approved &&
                request.CreationTime >= period.StartUtc && request.CreationTime < period.EndUtc);
            var totals = await AsyncExecuter.ToListAsync(requests.GroupBy(_ => 1).Select(group => new
            {
                Count = group.Count(), Amount = group.Sum(request => request.ApprovedAmount - request.ProcessedAmount)
            }), cancellationToken);
            var total = totals.SingleOrDefault();
            work.Add(new("refundPayment", total?.Count ?? 0, total?.Amount ?? 0m));
        }
        return work;
    }

    public async Task<FinanceDashboardActivityDto> GetActivityAsync(Guid academicYearId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default, FinanceDashboardFilter? filter = null, bool roleView = false)
    {
        await EnsureYearAsync(academicYearId);
        await ValidatePeriodAsync(academicYearId, from, to, cancellationToken);
        var scope = await userScope.GetCurrentUserScopeAsync();
        var yearWide = scope.HasAcademicYearWideScope(academicYearId);
        var grants = await permissionChecker.IsGrantedAsync(roleView ? RoleActivityPermissions : ActivityPermissions);
        var result = await activity.ReadAsync(academicYearId, from, to,
            CanRead(grants, Permissions.Fees_FeeCollections.View),
            CanRead(grants, Permissions.Accounts_IncomeTracking.View),
            CanRead(grants, Permissions.Accounts_ExpenseTracking.View),
            yearWide, cancellationToken, filter);
        if (!roleView) return result;

        return result with
        {
            YearWideAccounts = yearWide,
            PaidRefunds = CanRead(grants, Permissions.Fees_Refund.View)
                ? await ReadPaidRefundsAsync(academicYearId, from, to, filter, cancellationToken) : null
        };
    }

    private async Task<decimal?> ReadPaidRefundsAsync(Guid academicYearId, DateOnly from, DateOnly to,
        FinanceDashboardFilter? filter, CancellationToken cancellationToken)
    {
        var (start, end) = AccountsRegisterPeriod.Resolve(from.ToDateTime(TimeOnly.MinValue),
            to.ToDateTime(TimeOnly.MinValue), null, null);
        var startAt = new DateTimeOffset(start, TimeSpan.Zero);
        var endAt = new DateTimeOffset(end, TimeSpan.Zero);
        var visibleIds = await refunds.GetDashboardVisibleRefundRequestIdsAsync(academicYearId);
        var requests = (await refundRepository.GetQueryableAsync()).Where(request =>
            request.TenantId == CurrentTenant.Id && request.AcademicYearId == academicYearId &&
            visibleIds.Contains(request.Id));
        if (filter is { HasSelection: true })
        {
            var payers = await payerScope.FilterAsync(await payerScope.ReadAsync(academicYearId, cancellationToken),
                academicYearId, filter);
            var students = payers.Placements.Select(row => row.StudentId);
            var accounts = payers.Accounts.Select(row => row.Id);
            requests = requests.Where(request => request.FinanceFeeAccountId.HasValue
                ? accounts.Contains(request.FinanceFeeAccountId.Value)
                : request.StudentId.HasValue && students.Contains(request.StudentId.Value));
        }

        var processedRequests = requests.Where(request => request.Status == FeeRefundStatus.Processed);
        var legacy = await AsyncExecuter.ToListAsync(processedRequests.Where(request =>
                request.ProcessedAmount > 0 &&
                !request.Settlements.Any(settlement => settlement.Status == FeeRefundSettlementStatus.Processed))
            .Select(request => request.ProcessedAt), cancellationToken);
        if (legacy.Any(date => !date.HasValue || date.Value >= startAt && date.Value < endAt)) return null;

        var payouts = await AsyncExecuter.ToListAsync(processedRequests.SelectMany(request => request.Settlements)
            .Where(settlement => settlement.Status == FeeRefundSettlementStatus.Processed)
            .Select(settlement => new { settlement.SettlementDate, settlement.Amount }), cancellationToken);
        return payouts.Where(payout => payout.SettlementDate >= startAt && payout.SettlementDate < endAt)
            .Sum(payout => payout.Amount);
    }

    private static bool CanRead(MultiplePermissionGrantResult grants, string permission) =>
        grants.Result.GetValueOrDefault(permission) == PermissionGrantResult.Granted;

    private async Task ValidatePeriodAsync(Guid academicYearId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var year = await years.GetAsync(academicYearId, cancellationToken: cancellationToken);
        if (from > to || from < DateOnly.FromDateTime(year.StartDate) || to > DateOnly.FromDateTime(year.EndDate))
            throw InvalidPeriod();
    }

    private static AbpValidationException InvalidPeriod() =>
        new("Select dates within the academic year.",
            [new ValidationResult("Select dates within the academic year.", ["from", "to"])]);

    private Task EnsureYearAsync(Guid academicYearId)
    {
        if (!CurrentTenant.Id.HasValue || !CurrentUser.Id.HasValue || academicYearId == Guid.Empty)
            throw new AbpAuthorizationException();

        return financeScope.EnsureCollectionYearAccessibleAsync(academicYearId);
    }
}
