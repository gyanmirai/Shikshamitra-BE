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
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.FeeAdjustment;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.Finance.Fees.FeeRefund.Repositories;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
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
    IConcessionRequestRepository concessionRepository,
    IFeeRefundRepository refundRepository,
    IAcademicYearRepository years,
    IFinanceAcademicScopeAccessService userScope,
    FinanceDashboardPayerScope payerScope) : ApplicationService, IFinanceDashboardAppService
{
    public async Task<FinanceDashboardOverviewDto> GetOverviewAsync(Guid academicYearId, DateOnly? from = null,
        DateOnly? to = null, CancellationToken cancellationToken = default, FinanceDashboardFilter? filter = null, bool roleView = false)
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
        var canReadCollections = await CanReadAsync(Permissions.Fees_FeeCollections.View);
        var visibleBalances = canReadCollections
            ? await balances.ReadDashboardBalancesAsync(academicYearId,
                await CanReadAsync(Permissions.Fees_Charges.View), cancellationToken, from, to, filter,
                includeAging: roleView && !period.HasValue)
            : null;

        if (filter is { HasSelection: true } || (roleView && period.HasValue))
            return new(visibleBalances, [], null);

        var legacyAdminView = !roleView && (await userScope.GetCurrentUserScopeAsync()).IsAdmin;
        var work = new List<FinanceDashboardWorkDto>();
        if (legacyAdminView && await CanReadAsync(Permissions.Fees_Concession.View))
        {
            var visibleIds = await concessions.GetVisibleConcessionRequestIdsAsync(academicYearId);
            var rows = (await concessionRepository.GetQueryableAsync()).Where(request =>
                request.TenantId == CurrentTenant.Id && request.AcademicYearId == academicYearId &&
                request.Status == ConcessionRequestStatus.Pending && visibleIds.Contains(request.Id));
            if (period is { } concessionPeriod)
                rows = rows.Where(request => (request.SubmittedOn ?? request.CreationTime) >= concessionPeriod.StartUtc &&
                    (request.SubmittedOn ?? request.CreationTime) < concessionPeriod.EndUtc);
            var count = await AsyncExecuter.CountAsync(rows, cancellationToken);
            work.Add(new("concessionReview", count));
        }

        FinanceDashboardWorkDto? awaitingPayment = null;
        var canReadRefunds = await CanReadAsync(Permissions.Fees_Refund.View);
        var canSeePayouts = legacyAdminView || canReadRefunds && await CanReadAsync(Permissions.Fees_Refund.Process);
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
            ReviewWork = await ReadReviewWorkAsync(academicYearId, cancellationToken),
            AcademicClasses = academic.Classes,
            AcademicDivisions = academic.Divisions
        };
    }

    private async Task<IReadOnlyList<FinanceDashboardWorkDto>> ReadReviewWorkAsync(
        Guid academicYearId, CancellationToken cancellationToken)
    {
        var work = new List<FinanceDashboardWorkDto>();
        if (await CanReadAsync(Permissions.Fees_Charges.View) &&
            (await CanReadAsync(Permissions.Fees_Charges.Approve) || await CanReadAsync(Permissions.Fees_Charges.Reject)))
            work.Add(new("chargeReview", await charges.CountReviewableChargesAsync(academicYearId)));

        if (await CanReadAsync(Permissions.Fees_Concession.View) &&
            (await CanReadAsync(Permissions.Fees_Concession.Approve) || await CanReadAsync(Permissions.Fees_Concession.Reject)))
        {
            var visible = await concessions.GetVisibleConcessionRequestIdsAsync(academicYearId);
            var reviewable = await concessions.GetReviewableConcessionIdsAsync(academicYearId);
            work.Add(new("concessionReview", await AsyncExecuter.CountAsync(
                reviewable.Where(id => visible.Contains(id)), cancellationToken)));
        }

        if (await CanReadAsync(Permissions.Fees_Refund.View) &&
            (await CanReadAsync(Permissions.Fees_Refund.Approve) || await CanReadAsync(Permissions.Fees_Refund.Reject)))
            work.Add(new("refundReview", await refunds.CountReviewableRefundsAsync(academicYearId)));

        if (await CanReadAsync(Permissions.Fees_Adjustment.View))
        {
            var canApprove = await CanReadAsync(Permissions.Fees_Adjustment.Approve);
            var canReject = await CanReadAsync(Permissions.Fees_Adjustment.Reject);
            if (canApprove || canReject)
                work.Add(new("adjustmentReview", await adjustments.CountReviewableAdjustmentsAsync(
                    academicYearId, canApprove, canReject)));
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
        var result = await activity.ReadAsync(academicYearId, from, to,
            await CanReadAsync(Permissions.Fees_FeeCollections.View),
            await CanReadAsync(Permissions.Accounts_IncomeTracking.View),
            await CanReadAsync(Permissions.Accounts_ExpenseTracking.View),
            yearWide, cancellationToken, filter);
        if (!roleView) return result;

        return result with
        {
            YearWideAccounts = yearWide,
            PaidRefunds = await ReadPaidRefundsAsync(academicYearId, from, to, filter, cancellationToken)
        };
    }

    private async Task<decimal?> ReadPaidRefundsAsync(Guid academicYearId, DateOnly from, DateOnly to,
        FinanceDashboardFilter? filter, CancellationToken cancellationToken)
    {
        if (!await CanReadAsync(Permissions.Fees_Refund.View)) return null;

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

    private Task<bool> CanReadAsync(string permission) => AuthorizationService.IsGrantedAsync(permission);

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
