using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Accounts.CashManagement;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Fees.FeeRefund.Dtos;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Users;

namespace ShikshaMitra.Finance.Fees.FeeRefund;

public partial class FeeRefundAppService
{
    private async Task CompleteCashOnApprovalAsync(FeeRefundRequest request, FeeRefundActionDto? input = null)
    {
        if (request.WorkflowVersion != 1 || request.RefundMethod != "Cash") return;
        await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Process);
        var policy = string.IsNullOrWhiteSpace(request.PolicySnapshotJson) ? null
            : JsonSerializer.Deserialize<RefundPolicySnapshot>(request.PolicySnapshotJson);
        var categoryId = input?.ExpenseCategoryId ?? policy?.ExpenseCategoryId;
        await CompleteCashPayoutAsync(request, categoryId,
            retainingReference: categoryId == policy?.ExpenseCategoryId);
    }

    // The concession approval owns the transactional unit of work and replay key.
    internal async Task CompleteConcessionCashPayoutAsync(FeeRefundRequest request, Guid expenseCategoryId)
    {
        if (!request.ConcessionRequestId.HasValue || request.WorkflowVersion != 1 || request.RefundMethod != "Cash")
            throw new BusinessException(FeeRefundErrorCodes.PaymentNotSettled);
        await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Approve);
        await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Process);
        await financeScopeAccessService.EnsureCollectionPayerAccessibleAsync(request.StudentId, request.FinanceFeeAccountId);
        await CompleteCashPayoutAsync(request, expenseCategoryId);
    }

    internal async Task<bool> CanFundConcessionCashAsync(Guid academicYearId, decimal amount) =>
        await LazyServiceProvider.LazyGetRequiredService<CashExpenseAllocator>()
            .GetAvailableAsync(academicYearId, new DateTimeOffset(Clock.Now).ToUniversalTime()) >= amount;

    private async Task CompleteCashPayoutAsync(FeeRefundRequest request, Guid? expenseCategoryId,
        bool retainingReference = false)
    {
        if (request.RefundPaymentDetails is not CashRefundDetails cash || string.IsNullOrWhiteSpace(cash.ReceivedBy))
            throw new BusinessException(FeeRefundErrorCodes.PaymentNotSettled);
        var category = await routingManager.RequireCategoryAsync(request.AcademicYearId, expenseCategoryId,
            TransactionType.Expense, retainingReference: retainingReference);
        var date = new DateTimeOffset(Clock.Now).ToUniversalTime();
        request.SetPayoutRouting(category.Id, category.Name, null, null, "Cash");
        var key = $"cash-approval:{request.Id:N}";
        var evidence = $"Cash payout authorized for {cash.ReceivedBy}.";
        var payout = request.RecordPayout(GuidGenerator.Create(), currentUser.GetId(), key,
            "Cash", request.ApprovedAmount, date, $"CASH-{request.VoucherNumber}", null, null, evidence);
        await feeRefundRepository.StageNewSettlementAsync(payout);
        await CompleteRecordedPayoutAsync(request, payout, key, evidence);
    }

    private async Task RecordPooledRefundExpenseAsync(FeeRefundRequest request, FeeRefundSettlement payout, Guid categoryId)
    {
        var expense = Transaction.Automatic(GuidGenerator.Create(), CurrentTenant.Id, request.AcademicYearId, categoryId,
            request.ExpenseCategoryName!, null, null, request.VoucherNumber, payout.Amount,
            PayoutMethodValue(payout.Method), payout.SettlementDate.UtcDateTime, TransactionType.Expense,
            $"refund:{payout.Id:N}", request.Id, request.StudentId, financeFeeAccountId: request.FinanceFeeAccountId,
            employeeId: request.EmployeeId);
        if (request.RefundPaymentDetails is CashRefundDetails cash && !string.IsNullOrWhiteSpace(cash.ReceivedBy))
            expense.ExtraProperties["Counterparty"] = cash.ReceivedBy.Trim();
        await LazyServiceProvider.LazyGetRequiredService<CashExpenseAllocator>()
            .AllocateAsync(expense, payout.SettlementDate);
        await LazyServiceProvider.LazyGetRequiredService<IRepository<Transaction, Guid>>().InsertAsync(expense, autoSave: true);
    }
}
