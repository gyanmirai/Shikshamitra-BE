using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.FeeRefund.Repositories;
using Volo.Abp;
using Volo.Abp.Domain.Services;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.FeeRefund;

public sealed record RefundLineSpec(Guid? DueFeeId, Guid? SourceAllocationId, Guid? SourceReceiptId,
    Guid? FeeHeadId, string FeeHeadName, string InstallmentLabel, decimal SettledPaidAmount,
    decimal Amount, decimal CalculatedAmount, Guid? ChargeId = null, Guid? LateFeeDueFeeId = null);

public partial class FeeRefundManager(IFeeRefundRepository repository, IDueFeeRepository dueFeeRepository,
    IRepository<FinanceFeeAccount, Guid> accountRepository,
    PaidChargeRefundService paidChargeRefundService,
    PaidLateFeeRefundService paidLateFeeRefundService,
    ICurrentTenant currentTenant) : DomainService
{
    public async Task<FeeRefundRequest> CreatePendingAsync(Guid? studentId, Guid academicYearId,
        Guid? assignmentId, Guid policyId, Guid policyVersionId, Guid receiptId, string receiptNumber,
        IReadOnlyCollection<RefundLineSpec> lines, string? method, RefundPaymentDetails? details,
        string? reason, string policySnapshot, string calculationSnapshot, string calculationHash,
        Guid submittedBy, string idempotencyKey, Guid? replacesRequestId, Guid? financeFeeAccountId = null,
        bool requestedByParent = false)
    {
        await ValidateLinesAsync(studentId, assignmentId, lines, null, financeFeeAccountId, academicYearId);
        if (financeFeeAccountId.HasValue && !assignmentId.HasValue)
        {
            var account = await accountRepository.GetAsync(financeFeeAccountId.Value);
            var reference = account.GetPolicyReference("refund");
            if (reference == null || reference.Value.PolicyId != policyId || reference.Value.VersionId != policyVersionId)
                throw new BusinessException(FeeRefundErrorCodes.PolicyVersionInvalid);
        }
        var request = new FeeRefundRequest(GuidGenerator.Create(), currentTenant.Id, studentId,
            academicYearId, GenerateVoucherNumber(), method, details, reason, financeFeeAccountId: financeFeeAccountId,
            requestedByParent: requestedByParent);
        request.PinPolicy(assignmentId, policyId, policyVersionId, receiptId, receiptNumber,
            policySnapshot, calculationSnapshot, calculationHash);
        foreach (var line in lines)
            request.AddLine(ToEntity(request.Id, line));
        request.UseSimpleWorkflow(submittedBy, idempotencyKey, replacesRequestId);
        return await repository.InsertAsync(request, autoSave: false);
    }

    public async Task<FeeRefundRequest> CreateFromConcessionAsync(Guid? studentId, Guid academicYearId,
        Guid assignmentId, Guid concessionRequestId, Guid receiptId, string receiptNumber,
        IReadOnlyCollection<RefundLineSpec> lines, string calculationSnapshot, string calculationHash,
        Guid submittedBy, string? method = null, RefundPaymentDetails? details = null,
        string? reason = null, string? idempotencyKey = null, Guid? replacesRequestId = null,
        Guid? financeFeeAccountId = null)
    {
        if (!studentId.HasValue) throw new BusinessException(FeeRefundErrorCodes.AssignmentMismatch);
        await ValidateLinesAsync(studentId, assignmentId, lines, null, financeFeeAccountId, academicYearId);
        var request = new FeeRefundRequest(GuidGenerator.Create(), currentTenant.Id, studentId,
            academicYearId, GenerateVoucherNumber(), method, details,
            reason ?? $"Approved concession {concessionRequestId}", financeFeeAccountId: financeFeeAccountId);
        request.PinConcession(assignmentId, concessionRequestId, receiptId, receiptNumber,
            calculationSnapshot, calculationHash);
        request.ExtraProperties[FeeRefundRequest.PooledConcessionCashKey] = true;
        foreach (var line in lines)
            request.AddLine(ToEntity(request.Id, line));
        request.UseSimpleWorkflow(submittedBy, idempotencyKey, replacesRequestId);
        return await repository.InsertAsync(request, autoSave: false);
    }

    public async Task UpdateEditableRequestAsync(FeeRefundRequest request, IReadOnlyCollection<RefundLineSpec> lines,
        string? method, RefundPaymentDetails? details, string? reason,
        string calculationSnapshot, string calculationHash)
    {
        if (!request.CanEdit)
            throw new BusinessException(FeeRefundErrorCodes.CannotModifyNonPendingRefund);
        if (!request.StudentFeeStructureId.HasValue && !request.FinanceFeeAccountId.HasValue)
            throw new BusinessException(FeeRefundErrorCodes.PolicyVersionInvalid);
        await ValidateLinesAsync(request.StudentId, request.StudentFeeStructureId, lines, request.Id,
            request.FinanceFeeAccountId, request.AcademicYearId);
        request.ReplaceLines(lines.Select(x => ToEntity(request.Id, x)).ToList());
        request.UpdatePaymentDetails(method, details);
        request.UpdateReason(reason);
        request.UpdateEvidence(calculationSnapshot, calculationHash);
    }

    public async Task ApproveAsync(FeeRefundRequest request, Guid userId, string? notes)
    {
        if (request.FinanceExternalSourceLinkId.HasValue)
        {
            await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.ExternalReceivables.FinanceExternalRefundWorkflow>()
                .ApproveAsync(request, userId, notes);
            return;
        }
        var dueIds = request.Lines.Where(x => x.DueFeeId.HasValue).Select(x => x.DueFeeId!.Value).Distinct().ToList();
        var dues = (await dueFeeRepository.GetListAsync(x => dueIds.Contains(x.Id))).ToDictionary(x => x.Id);
        var reserved = await repository.GetActiveReservedAmountsAsync(dueIds, request.Id);
        var allocationIds = request.Lines.Where(x => x.SourceAllocationId.HasValue)
            .Select(x => x.SourceAllocationId!.Value).Distinct().ToList();
        var allocationCommitted = await repository.GetCommittedAllocationAmountsAsync(allocationIds, request.Id);
        var principalAllocationIds = request.Lines.Where(x => x.DueFeeId.HasValue && x.SourceAllocationId.HasValue)
            .Select(x => x.SourceAllocationId!.Value).Distinct().ToList();
        var currentAllocations = principalAllocationIds.Count == 0
            ? new Dictionary<Guid, FeeCollectionDueFeeAllocation>()
            : (await LazyServiceProvider.LazyGetRequiredService<IRepository<FeeCollectionDueFeeAllocation, Guid>>()
                .GetListAsync(x => Enumerable.Contains(principalAllocationIds, x.Id))).ToDictionary(x => x.Id);
        var charges = await paidChargeRefundService.GetSourcesAsync(request.StudentId, request.AcademicYearId,
            request.FinanceFeeAccountId, null, request.Id);
        var lateFees = request.Lines.Any(x => x.LateFeeDueFeeId.HasValue)
            ? await paidLateFeeRefundService.GetSourcesAsync(request.StudentId, request.AcademicYearId,
                request.FinanceFeeAccountId, null, request.Id, request.StudentFeeStructureId)
            : [];
        var reservations = new List<FeeRefundReservation>();
        var policy = request.ConcessionRequestId.HasValue || string.IsNullOrWhiteSpace(request.PolicySnapshotJson)
            ? null : JsonSerializer.Deserialize<RefundPolicySnapshot>(request.PolicySnapshotJson);
        var originalPaid = 0m;
        var committed = 0m;
        void CheckPolicyAllocation(FeeRefundLine line, decimal paid, decimal used)
        {
            originalPaid += paid;
            committed += used;
            if (policy != null && line.CalculatedAmount > RefundPolicyCalculationService.GetAllocationRemaining(policy, paid, used))
                throw new BusinessException(FeeRefundErrorCodes.RefundExceedsPolicyAmount);
        }
        var dueRemaining = dues.ToDictionary(x => x.Key,
            x => x.Value.RefundableBalance - reserved.GetValueOrDefault(x.Key));
        foreach (var line in request.Lines.Where(x => x.CalculatedAmount > 0 ||
            policy?.AmountMode is RefundAmountMode.FixedAmount or RefundAmountMode.Percentage))
        {
            if (line.LateFeeDueFeeId.HasValue)
            {
                var source = lateFees.SingleOrDefault(x => x.DueFeeId == line.LateFeeDueFeeId && x.AllocationId == line.SourceAllocationId && x.ReceiptId == line.SourceReceiptId);
                if (source == null || line.CalculatedAmount > source.Available)
                    throw new BusinessException(FeeRefundErrorCodes.ReservationConflict);
                CheckPolicyAllocation(line, source.Paid, source.Committed);
                if (line.CalculatedAmount > 0) reservations.Add(new FeeRefundReservation(GuidGenerator.Create(), request.Id, line.Id,
                    null, line.SourceAllocationId, line.CalculatedAmount));
                continue;
            }
            if (line.ChargeId.HasValue)
            {
                var source = charges.SingleOrDefault(x => x.ChargeId == line.ChargeId && x.AllocationId == line.SourceAllocationId && x.ReceiptId == line.SourceReceiptId);
                if (source == null || line.CalculatedAmount > source.Available)
                    throw new BusinessException(FeeRefundErrorCodes.ReservationConflict);
                CheckPolicyAllocation(line, source.Paid, source.Committed);
                if (line.CalculatedAmount > 0) reservations.Add(new FeeRefundReservation(GuidGenerator.Create(), request.Id, line.Id,
                    null, line.SourceAllocationId, line.CalculatedAmount, line.ChargeId));
                continue;
            }
            if (!dues.TryGetValue(line.DueFeeId!.Value, out var due))
                throw new BusinessException(FeeRefundErrorCodes.RefundLineNotFound);
            var available = dueRemaining[line.DueFeeId!.Value];
            if (line.CalculatedAmount > available)
                throw new BusinessException(FeeRefundErrorCodes.ReservationConflict)
                    .WithData("DueFeeId", line.DueFeeId).WithData("Requested", line.CalculatedAmount).WithData("Available", available);
            if (line.SourceAllocationId.HasValue)
            {
                if (!currentAllocations.TryGetValue(line.SourceAllocationId.Value, out var source) || source.DueFeeId != line.DueFeeId)
                    throw new BusinessException(FeeRefundErrorCodes.ReservationConflict);
                // The saved settled amount is the request's net eligibility snapshot.
                // Subtract current commitments once from the canonical gross allocation.
                var allocationAvailable = Math.Max(0m, Convert.ToDecimal(source.Amount) -
                    allocationCommitted.GetValueOrDefault(line.SourceAllocationId.Value));
                if (line.CalculatedAmount > allocationAvailable)
                    throw new BusinessException(FeeRefundErrorCodes.ReservationConflict)
                        .WithData("SourceAllocationId", line.SourceAllocationId.Value)
                        .WithData("Requested", line.CalculatedAmount).WithData("Available", allocationAvailable);
                CheckPolicyAllocation(line, Convert.ToDecimal(source.Amount), allocationCommitted.GetValueOrDefault(source.Id));
            }
            if (line.CalculatedAmount > 0) reservations.Add(new FeeRefundReservation(GuidGenerator.Create(), request.Id, line.Id,
                line.DueFeeId, line.SourceAllocationId, line.CalculatedAmount));
            dueRemaining[line.DueFeeId!.Value] -= line.CalculatedAmount;
        }
        if (policy?.AmountMode is RefundAmountMode.FixedAmount or RefundAmountMode.Percentage)
        {
            var studentId = request.StudentId;
            if (!studentId.HasValue && request.FinanceFeeAccountId.HasValue)
                studentId = (await accountRepository.GetAsync(request.FinanceFeeAccountId.Value)).StudentId;
            var yearCommitted = studentId.HasValue
                ? await repository.GetStudentYearCommittedAmountAsync(studentId.Value, request.AcademicYearId, request.Id)
                : await repository.GetAccountYearCommittedAmountAsync(request.FinanceFeeAccountId!.Value, request.AcademicYearId, request.Id);
            var allowed = LazyServiceProvider.LazyGetRequiredService<RefundPolicyCalculationService>().Calculate(policy,
                new RefundPolicyCalculationInput(originalPaid, committed, 0m, yearCommitted, request.Lines.Sum(x => x.RequestedAmount))).FinalRefund;
            if (request.CalculatedAmount > allowed)
                throw new BusinessException(FeeRefundErrorCodes.RefundExceedsPolicyAmount)
                    .WithData("Requested", request.CalculatedAmount).WithData("Allowed", allowed);
        }
        request.Approve(userId, reservations, notes);
    }

    public async Task<FeeRefundSettlement> ProcessAsync(FeeRefundRequest request, Guid userId,
        string idempotencyKey, string method, decimal amount, DateTimeOffset date,
        string? reference, string? paymentDetailsJson)
    {
        var existing = request.Settlements.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
        if (existing?.Status == FeeRefundSettlementStatus.Processed) return existing;
        var settlement = request.StartProcessing(GuidGenerator.Create(), userId, idempotencyKey,
            method, amount, date, reference, paymentDetailsJson);
        if (settlement.Status == FeeRefundSettlementStatus.Processed) return settlement;
        var dueIds = request.Lines.Where(x => x.DueFeeId.HasValue).Select(x => x.DueFeeId!.Value).Distinct().ToList();
        var dues = (await dueFeeRepository.GetListAsync(x => dueIds.Contains(x.Id))).ToDictionary(x => x.Id);
        foreach (var line in request.Lines.Where(x => x.DueFeeId.HasValue && x.ApprovedAmount > 0))
        {
            if (!dues.TryGetValue(line.DueFeeId!.Value, out var due)) throw new BusinessException(FeeRefundErrorCodes.RefundLineNotFound);
            due.ApplyRefund(line.ApprovedAmount);
        }
        await dueFeeRepository.UpdateManyAsync(dues.Values, autoSave: false);
        request.CompleteSettlement(settlement.Id, userId);
        return settlement;
    }

    public async Task ConfirmPayoutAsync(FeeRefundRequest request, Guid settlementId, Guid userId,
        string key, string evidenceReference)
    {
        var dueIds = request.Lines.Where(x => x.DueFeeId.HasValue).Select(x => x.DueFeeId!.Value).Distinct().ToList();
        var dues = (await dueFeeRepository.GetListAsync(x => dueIds.Contains(x.Id))).ToDictionary(x => x.Id);
        foreach (var line in request.Lines.Where(x => x.DueFeeId.HasValue && x.ApprovedAmount > 0))
        {
            if (!dues.TryGetValue(line.DueFeeId!.Value, out var due))
                throw new BusinessException(FeeRefundErrorCodes.RefundLineNotFound);
            due.ApplyRefund(line.ApprovedAmount);
        }
        request.ConfirmPayout(settlementId, userId, key, evidenceReference);
        await dueFeeRepository.UpdateManyAsync(dues.Values, autoSave: false);
    }

    public async Task ReturnPayoutAsync(FeeRefundRequest request, Guid settlementId, Guid userId,
        string reason)
    {
        var dueIds = request.Lines.Where(x => x.DueFeeId.HasValue).Select(x => x.DueFeeId!.Value).Distinct().ToList();
        var dues = (await dueFeeRepository.GetListAsync(x => dueIds.Contains(x.Id))).ToDictionary(x => x.Id);
        foreach (var line in request.Lines.Where(x => x.DueFeeId.HasValue && x.ProcessedAmount > 0))
        {
            if (!dues.TryGetValue(line.DueFeeId!.Value, out var due))
                throw new BusinessException(FeeRefundErrorCodes.RefundLineNotFound);
            due.ReverseRefund(line.ProcessedAmount);
        }
        request.RecordReturnedPayout(settlementId, userId, reason);
        await dueFeeRepository.UpdateManyAsync(dues.Values, autoSave: false);
    }

    public async Task ReverseAsync(FeeRefundRequest request, Guid settlementId, Guid userId, string reason)
    {
        var dueIds = request.Lines.Where(x => x.DueFeeId.HasValue).Select(x => x.DueFeeId!.Value).Distinct().ToList();
        var dues = (await dueFeeRepository.GetListAsync(x => dueIds.Contains(x.Id))).ToDictionary(x => x.Id);
        foreach (var line in request.Lines.Where(x => x.DueFeeId.HasValue && x.ProcessedAmount > 0))
        {
            if (!dues.TryGetValue(line.DueFeeId!.Value, out var due)) throw new BusinessException(FeeRefundErrorCodes.RefundLineNotFound);
            due.ReverseRefund(line.ProcessedAmount);
        }
        await dueFeeRepository.UpdateManyAsync(dues.Values, autoSave: false);
        request.Reverse(settlementId, userId, reason);
    }

    private async Task ValidateLinesAsync(Guid? studentId, Guid? assignmentId,
        IReadOnlyCollection<RefundLineSpec> lines, Guid? requestId, Guid? financeFeeAccountId = null,
        Guid? academicYearId = null)
    {
        FinanceFeePayerIdentity.Validate(studentId, financeFeeAccountId);
        if (!assignmentId.HasValue && !financeFeeAccountId.HasValue)
            throw new BusinessException(FeeRefundErrorCodes.AssignmentMismatch);
        if (financeFeeAccountId.HasValue)
        {
            var account = await accountRepository.GetAsync(financeFeeAccountId.Value);
            if (account.AcademicYearId != academicYearId ||
                (studentId.HasValue && account.StudentId != studentId))
                throw new BusinessException(FeeRefundErrorCodes.AssignmentMismatch);
        }
        if (lines.Count == 0 || lines.Sum(x => x.CalculatedAmount) <= 0 || lines.Any(x => x.Amount <= 0 || x.CalculatedAmount < 0 || x.CalculatedAmount > x.Amount) ||
            lines.Any(x => !x.SourceAllocationId.HasValue) ||
            lines.GroupBy(x => x.SourceAllocationId).Any(g => g.Count() > 1))
            throw new BusinessException(FeeRefundErrorCodes.RefundLineNotFound);
        var ids = lines.Where(x => x.DueFeeId.HasValue).Select(x => x.DueFeeId!.Value).Distinct().ToList();
        var dues = await dueFeeRepository.GetListAsync(x => ids.Contains(x.Id));
        if (dues.Count != ids.Count) throw new BusinessException(FeeRefundErrorCodes.RefundLineNotFound);
        var reserved = await repository.GetActiveReservedAmountsAsync(ids, requestId);
        var dueRemaining = dues.ToDictionary(x => x.Id,
            x => x.RefundableBalance - reserved.GetValueOrDefault(x.Id));
        var charges = await paidChargeRefundService.GetSourcesAsync(studentId, academicYearId!.Value,
            financeFeeAccountId, null, requestId);
        var lateFees = lines.Any(x => x.LateFeeDueFeeId.HasValue)
            ? await paidLateFeeRefundService.GetSourcesAsync(studentId, academicYearId.Value,
                financeFeeAccountId, null, requestId, assignmentId)
            : [];
        foreach (var line in lines)
        {
            if (line.LateFeeDueFeeId.HasValue)
            {
                var source = lateFees.SingleOrDefault(x => x.DueFeeId == line.LateFeeDueFeeId && x.AllocationId == line.SourceAllocationId && x.ReceiptId == line.SourceReceiptId);
                if (line.DueFeeId.HasValue || line.ChargeId.HasValue || source == null || line.Amount > source.Available)
                    throw new BusinessException(FeeRefundErrorCodes.InsufficientRefundBalance);
                continue;
            }
            if (line.ChargeId.HasValue)
            {
                var source = charges.SingleOrDefault(x => x.ChargeId == line.ChargeId && x.AllocationId == line.SourceAllocationId && x.ReceiptId == line.SourceReceiptId);
                if (line.DueFeeId.HasValue || source == null || line.Amount > source.Available)
                    throw new BusinessException(FeeRefundErrorCodes.InsufficientRefundBalance);
                continue;
            }
            var due = dues.Single(x => x.Id == line.DueFeeId);
            if (financeFeeAccountId.HasValue
                ? due.FinanceFeeAccountId != financeFeeAccountId
                : due.StudentId != studentId || due.StudentFeeStructureId != assignmentId)
                throw new BusinessException(FeeRefundErrorCodes.AssignmentMismatch);
            var available = Math.Min(dueRemaining[due.Id], line.SettledPaidAmount);
            if (line.Amount > available)
                throw new BusinessException(FeeRefundErrorCodes.InsufficientRefundBalance)
                    .WithData("DueFeeId", due.Id).WithData("Requested", line.Amount).WithData("Available", available);
            dueRemaining[due.Id] -= line.Amount;
        }
    }

    private FeeRefundLine ToEntity(Guid requestId, RefundLineSpec line) => new(GuidGenerator.Create(), requestId,
        line.DueFeeId, line.SourceAllocationId, line.SourceReceiptId, line.FeeHeadId,
        line.FeeHeadName, line.InstallmentLabel, line.SettledPaidAmount, line.Amount, line.CalculatedAmount, line.ChargeId, line.LateFeeDueFeeId);

    private static string GenerateVoucherNumber() => $"REF-{DateTime.UtcNow:yyyy}-{Guid.NewGuid():N}"[..21].ToUpperInvariant();

    public static RefundPaymentDetails? MapRefundPaymentDetails(string? method, Dictionary<string, object?>? details)
    {
        if (string.IsNullOrWhiteSpace(method)) return null;
        details ??= [];
        string Get(string key) => details.TryGetValue(key, out var v) ? v?.ToString() ?? string.Empty : string.Empty;
        string? GetOpt(string key) => details.TryGetValue(key, out var v) ? v?.ToString() : null;
        DateOnly Date(string key) => DateOnly.TryParse(Get(key), out var d) ? d : default;
        return method switch
        {
            "Cash" => new CashRefundDetails(Date("refundDate"), Get("receivedBy"), GetOpt("remarks")),
            "Cheque" => new ChequeRefundDetails(Date("refundDate"), Get("chequeNumber"), Get("payeeName"), Get("sourceBankAccount"), GetOpt("remarks")),
            "Demand Draft (DD)" => new DemandDraftRefundDetails(Date("issueDate"), Get("ddNumber"), Get("bankName"), Get("branchName"), Get("payeeName"), Get("sourceBankAccount"), GetOpt("remarks")),
            "Bank Transfer (NEFT/RTGS/IMPS)" => new BankTransferRefundDetails(Date("refundDate"), Get("sourceBankAccount"), Get("beneficiaryName"), Get("beneficiaryBankName"), Get("beneficiaryAccountNumber"), Get("ifscCode"), GetOpt("transactionId"), GetOpt("remarks")),
            "UPI" => new UpiRefundDetails(Date("refundDate"), Get("sourceBankAccount"), Get("beneficiaryName"), Get("upiId"), GetOpt("transactionId"), GetOpt("remarks")),
            _ => throw new BusinessException(FeeRefundErrorCodes.PayoutMethodNotAllowed),
        };
    }
}
