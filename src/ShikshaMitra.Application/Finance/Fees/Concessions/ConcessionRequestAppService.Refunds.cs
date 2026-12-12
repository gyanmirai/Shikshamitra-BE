using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.Finance.Fees.Receipts;
using Volo.Abp;
using Volo.Abp.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Localization;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.Concessions.Dtos;
using ShikshaMitra.Localization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Data;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Fees.Concessions;

public partial class ConcessionRequestAppService
{
	private IUnitOfWork BeginConcessionApprovalUnitOfWork() =>
		unitOfWorkManager.Begin(new AbpUnitOfWorkOptions
		{
			IsTransactional = true,
			IsolationLevel = IsolationLevel.Serializable,
		}, requiresNew: true);

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Add)]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View)]
	public async Task<ApiDataResponseDto<ConcessionRequestDetailDto>> CreateRefundRequestsAsync(
		Guid id, CreateConcessionRefundRequestsDto input)
	{
		using var uow = unitOfWorkManager.Begin(isTransactional: true);
		var replayId = await FindCommandReplayAsync("create_refunds", input.IdempotencyKey, input);
		var request = await concessionRequestRepository.GetWithDetailsAsync(id);
		await financeScopeAccessService.EnsureStudentAccessibleAsync(request.StudentId);
		if (replayId.HasValue)
		{
			if (replayId.Value != id) throw new BusinessException(FinanceConcessionErrorCodes.IdempotencyKeyConflict);
			return ApiDataResponseDto<ConcessionRequestDetailDto>.SuccessResult(await MapDetailAsync(request));
		}
		EnsureConcurrencyStamp(request, input.RequestConcurrencyStamp);
		if (request.Status is not (ConcessionRequestStatus.Approved or ConcessionRequestStatus.PartiallyReversed))
			throw new BusinessException(FinanceConcessionErrorCodes.InvalidTransition);
		var version = await financePolicyVersionRepository.GetAsync(request.ConcessionPolicyVersionId);
		var policy = JsonSerializer.Deserialize<ConcessionPolicySnapshot>(version.SnapshotJson)
			?? throw new BusinessException(ConcessionPolicyErrorCodes.PolicyVersionNotFound);
		if (policy.ApplyOn != ConcessionApplyOn.AllFees || policy.ShouldAutoCreateRefund ||
			request.HaveRefundRequestsBeenCreated() ||
			(await feeRefundRepository.GetListAsync(x => x.ConcessionRequestId == id)).Count > 0)
			throw new BusinessException(FinanceConcessionErrorCodes.InvalidTransition);
		var amounts = request.GetRemainingPaidConcessionAmounts();
		if (!amounts.Any(x => x.Value > 0m))
			throw new BusinessException(FinanceConcessionErrorCodes.RefundSourceUnavailable);
		var dueIds = amounts.Keys.ToList();
		var dueFees = await dueFeeRepository.GetListAsync(x => Enumerable.Contains(dueIds, x.Id));
		var sources = await BuildConcessionRefundSourcesAsync(request.StudentId, request.AcademicYearId,
			amounts, dueFees.ToDictionary(x => x.Id), projectNewOverpayment: false);
		var refunds = await CreateConcessionRefundRequestsAsync(request, sources);
		request.MarkRefundRequestsCreated();
		await concessionRequestRepository.UpdateAsync(request, autoSave: false);
		await RecordCommandReceiptAsync("create_refunds", input.IdempotencyKey, input, request.Id);
		await WriteRequestAuditAsync(request, "create_refunds", "Linked concession refunds created manually.", null,
			new { Amount = amounts.Values.Sum(), RefundRequestIds = refunds.Select(x => x.Id).ToList() });
		try
		{
			await uow.SaveChangesAsync();
			var detail = await MapDetailAsync(request);
			await uow.CompleteAsync();
			return ApiDataResponseDto<ConcessionRequestDetailDto>.SuccessResult(detail);
		}
		catch (AbpDbConcurrencyException) { throw new BusinessException(FinanceConcessionErrorCodes.ConcurrencyConflict); }
	}

	private sealed record ConcessionRefundSource(FeePaymentReceipt Receipt, List<RefundLineSpec> Lines);

	private sealed record ConcessionRefundPayment(
		string Method, Dictionary<string, object?> Details, Guid? ExpenseCategoryId);

	private static Dictionary<Guid, decimal> ProjectPaidConcessionAmounts(
		IReadOnlyDictionary<Guid, DueFee> dues, IEnumerable<(Guid DueFeeId, decimal Amount)> allocations) =>
		allocations.ToDictionary(x => x.DueFeeId, x =>
		{
			var due = dues[x.DueFeeId];
			return due.ProjectOverpaymentAfterCredit(x.Amount) - due.OverpaymentAmount;
		});

	private async Task PopulateRefundPreviewAsync(ConcessionRefundPreviewDto preview, Guid studentId,
		IReadOnlyDictionary<Guid, DueFee> dues, IReadOnlyDictionary<Guid, decimal> amounts)
	{
		preview.RefundRequestAmount = amounts.Values.Sum();
		if (!preview.AutoCreateRefund || preview.RefundRequestAmount <= 0m) return;

		preview.CanCompleteCashRefund =
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Approve) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Process);
		preview.AllowedRefundMethods = ["Cash", "Cheque", "Demand Draft (DD)", "Bank Transfer (NEFT/RTGS/IMPS)", "UPI"];
		try
		{
			var sources = await BuildConcessionRefundSourcesAsync(studentId, preview.AcademicYearId, amounts, dues);
			preview.RefundSources = sources.Select(x => new ConcessionRefundSourceDto(
				x.Receipt.Id, x.Receipt.ReceiptNumber, x.Lines.Sum(line => line.Amount))).ToList();
			preview.RefundPreviewFingerprint = ComputeRefundSourceFingerprint(sources);
			if (preview.CanCompleteCashRefund)
				preview.CanFundCashRefund = await LazyServiceProvider.LazyGetRequiredService<FeeRefundAppService>()
					.CanFundConcessionCashAsync(preview.AcademicYearId, preview.RefundRequestAmount);
		}
		catch (BusinessException exception) when (exception.Code is FinanceConcessionErrorCodes.RefundSourceUnavailable
			or FinanceConcessionErrorCodes.RefundPaymentAwaitingVerification)
		{
			var messages = LazyServiceProvider.LazyGetRequiredService<IStringLocalizer<ShikshaMitraResource>>();
			preview.RefundBlocker = messages[exception.Code!].Value;
		}
	}

	private static string ComputeRefundSourceFingerprint(IEnumerable<ConcessionRefundSource> sources) =>
		ComputeCommandHash(sources.Select(x => new
		{
			ReceiptId = x.Receipt.Id,
			Lines = x.Lines.OrderBy(line => line.DueFeeId).ThenBy(line => line.SourceAllocationId)
				.Select(line => new { line.DueFeeId, line.SourceAllocationId, line.Amount }),
		}));

	private async Task<ConcessionRefundPayment> RequireRefundPaymentAsync(
		ConcessionRefundPaymentDto? selection, IEnumerable<ConcessionRefundSource> sources)
	{
		if (selection is null)
			throw new BusinessException(FinanceConcessionErrorCodes.RefundPaymentRequired);
		if (!string.Equals(selection.PreviewFingerprint, ComputeRefundSourceFingerprint(sources), StringComparison.OrdinalIgnoreCase))
			throw new BusinessException(FinanceConcessionErrorCodes.PreviewChanged);

		var method = selection.Method switch
		{
			"Upi" => "UPI",
			"BankTransfer" => "Bank Transfer (NEFT/RTGS/IMPS)",
			"DemandDraft" => "Demand Draft (DD)",
			"Cash" or "Cheque" or "Demand Draft (DD)" or "Bank Transfer (NEFT/RTGS/IMPS)" or "UPI" => selection.Method,
			_ => throw new BusinessException(FeeRefundErrorCodes.PayoutMethodNotAllowed),
		};
		var fields = selection.PaymentDetails ?? [];
		var mapped = new Dictionary<string, object?>();
		void ReadField(string name, int maxLength, string? pattern = null)
		{
			var value = fields.GetValueOrDefault(name)?.Trim();
			if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength ||
				value.Any(char.IsControl) || (pattern != null && !Regex.IsMatch(value, pattern)))
				throw new BusinessException(FinanceConcessionErrorCodes.RefundPaymentInvalid).WithData("Field", name);
			mapped[name] = value;
		}

		switch (method)
		{
			case "Cash":
				await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Approve);
				await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Process);
				if (!selection.CashHandoverConfirmed || selection.ExpenseCategoryId is null || selection.ExpenseCategoryId == Guid.Empty)
					throw new BusinessException(FinanceConcessionErrorCodes.CashRefundConfirmationRequired);
				ReadField("receivedBy", 100);
				break;

			case "Cheque":
			case "Demand Draft (DD)":
				ReadField("payeeName", 100);
				break;

			case "Bank Transfer (NEFT/RTGS/IMPS)":
				ReadField("beneficiaryName", 100);
				ReadField("beneficiaryBankName", 100);
				ReadField("beneficiaryAccountNumber", 18, @"\A[0-9]{9,18}\z");
				ReadField("ifscCode", 11, @"\A[A-Z]{4}0[A-Z0-9]{6}\z");
				break;

			case "UPI":
				ReadField("beneficiaryName", 100);
				ReadField("upiId", 121, @"\A[a-zA-Z0-9._-]{2,100}@[a-zA-Z]{2,20}\z");
				break;
		}

		if (fields.Count != mapped.Count || (method != "Cash" &&
			(selection.ExpenseCategoryId.HasValue || selection.CashHandoverConfirmed)))
			throw new BusinessException(FinanceConcessionErrorCodes.RefundPaymentInvalid).WithData("Field", "paymentDetails");
		if (method == "Cash")
			mapped["refundDate"] = DateOnly.FromDateTime(Clock.Now).ToString("yyyy-MM-dd");

		return new(method, mapped, selection.ExpenseCategoryId);
	}

	private async Task<List<ConcessionRefundSource>> BuildConcessionRefundSourcesAsync(
		Guid studentId, Guid academicYearId,
		IReadOnlyDictionary<Guid, decimal> newOverpaymentByDueId,
		IReadOnlyDictionary<Guid, DueFee> dueFees,
		bool projectNewOverpayment = true)
	{
		var targets = newOverpaymentByDueId.Where(x => x.Value > 0m).ToList();
		if (targets.Count == 0) return [];

		var dueIds = targets.Select(x => x.Key).ToList();
		var allocations = await paymentAllocationRepository.GetListAsync(x => Enumerable.Contains(dueIds, x.DueFeeId));
		var transactionIds = allocations.Select(x => x.FeeRecordMetadataId).Distinct().ToList();
		var transactions = (await feeRecordMetadataRepository.GetListAsync(x => Enumerable.Contains(transactionIds, x.Id)))
			.Where(x => x.StudentId == studentId && x.AcademicYearId == academicYearId &&
				x.Status is not (FeeCollectionStatus.Reversed or FeeCollectionStatus.Cancelled))
			.ToDictionary(x => x.Id);
		var receipts = (await paymentReceiptRepository.GetListAsync(x =>
			Enumerable.Contains(transactionIds, x.FeeCollectionTransactionId) &&
			x.StudentId == studentId && x.AcademicYearId == academicYearId &&
			(x.ReceiptScope == FeeReceiptScope.Fee || x.ReceiptScope == FeeReceiptScope.Combined)))
			.Where(x => (x.ReceiptKind == FeeReceiptKind.FinalFee ||
				(x.ReceiptKind == FeeReceiptKind.ProvisionalFee &&
				 x.VerificationStatus == FeeReceiptVerificationStatus.Verified)) &&
				transactions.TryGetValue(x.FeeCollectionTransactionId, out var transaction) &&
				transaction.Status != FeeCollectionStatus.InReconciliation &&
				x.FinanceFeeAccountId == transaction.FinanceFeeAccountId)
			.GroupBy(x => x.FeeCollectionTransactionId)
			.ToDictionary(x => x.Key, x => x.OrderByDescending(r => r.ReceiptKind == FeeReceiptKind.FinalFee).First());
		var allocationIds = allocations.Select(x => x.Id).ToList();
		var committed = await feeRefundRepository.GetCommittedAllocationAmountsAsync(allocationIds, null);
		var reserved = await feeRefundRepository.GetActiveReservedAmountsAsync(dueIds, null);
		var linesByReceipt = new Dictionary<Guid, ConcessionRefundSource>();

		foreach (var target in targets)
		{
			var due = dueFees[target.Key];
			var projectedOverpayment = due.OverpaymentAmount + (projectNewOverpayment ? target.Value : 0m);
			var remaining = Math.Min(target.Value,
				Math.Max(0m, projectedOverpayment - reserved.GetValueOrDefault(due.Id) - due.ReservedPaidCreditAmount));
			if (remaining != target.Value)
				throw new BusinessException(FinanceConcessionErrorCodes.RefundSourceUnavailable)
					.WithData("DueFeeId", due.Id);
			var awaitingVerification = 0m;
			foreach (var allocation in allocations.Where(x => x.DueFeeId == due.Id)
				.OrderBy(x => x.CreationTime).ThenBy(x => x.Id))
			{
				var available = Math.Max(0m, Convert.ToDecimal(allocation.Amount) -
					committed.GetValueOrDefault(allocation.Id));
				if (available == 0m) continue;
				if (!receipts.TryGetValue(allocation.FeeRecordMetadataId, out var receipt) ||
					(receipt.FinanceFeeAccountId.HasValue && receipt.FinanceFeeAccountId != due.FinanceFeeAccountId))
				{
					if (transactions.TryGetValue(allocation.FeeRecordMetadataId, out var payment) &&
						payment.Status == FeeCollectionStatus.InReconciliation &&
						(!payment.FinanceFeeAccountId.HasValue || payment.FinanceFeeAccountId == due.FinanceFeeAccountId))
						awaitingVerification += available;
					continue;
				}
				var amount = Math.Min(remaining, available);
				if (!linesByReceipt.TryGetValue(receipt.Id, out var group))
					group = new(receipt, []);
				group.Lines.Add(new RefundLineSpec(due.Id, allocation.Id, receipt.Id,
					due.FeeHeadId, allocation.FeeHeadName ?? "Fee head",
					due.GetDisplayInstallmentLabel(), available, amount, amount));
				linesByReceipt[receipt.Id] = group;
				remaining -= amount;
				if (remaining == 0m) break;
			}
			if (remaining > 0m)
				throw new BusinessException(awaitingVerification >= remaining
					? FinanceConcessionErrorCodes.RefundPaymentAwaitingVerification
					: FinanceConcessionErrorCodes.RefundSourceUnavailable)
					.WithData("DueFeeId", due.Id)
					.WithData("Amount", remaining);
		}

		return linesByReceipt.Values.OrderBy(x => x.Receipt.Id).ToList();
	}

	private async Task<List<FeeRefundRequest>> ApplyApprovedConcessionAsync(ConcessionRequest request,
		IReadOnlyList<ConcessionDueFeeAllocation> allocations, IReadOnlyList<DueFee> dueFees,
		bool autoCreateRefund, ConcessionRefundPaymentDto? selection)
	{
		try
		{
			var dues = dueFees.ToDictionary(x => x.Id);
			var amounts = ProjectPaidConcessionAmounts(dues, allocations.Select(x => (x.DueFeeId, x.ConcessionAmount)));
			var createsRefund = autoCreateRefund && amounts.Values.Any(x => x > 0m);
			if (!createsRefund && selection != null)
				throw new BusinessException(FinanceConcessionErrorCodes.PreviewChanged);

			var sources = createsRefund
				? await BuildConcessionRefundSourcesAsync(request.StudentId, request.AcademicYearId, amounts, dues)
				: [];
			var payment = createsRefund ? await RequireRefundPaymentAsync(selection, sources) : null;
			var affectedDues = allocations.Select(x => dues[x.DueFeeId]).ToList();
			foreach (var allocation in allocations)
				dues[allocation.DueFeeId].ApplyConcession(allocation.ConcessionAmount);

			request.RecordPaidConcessionAmounts(amounts, autoCreateRefund);
			await dueFeeRepository.UpdateManyAsync(affectedDues, autoSave: false);
			var refunds = await CreateConcessionRefundRequestsAsync(request, sources, payment);
			if (refunds.Count > 0) request.MarkRefundRequestsCreated();
			return refunds;
		}
		catch (Exception exception) when (IsConcessionApprovalConcurrencyConflict(exception))
		{
			throw new BusinessException(FinanceConcessionErrorCodes.ConcurrencyConflict);
		}
	}

	private async Task<List<FeeRefundRequest>> CreateConcessionRefundRequestsAsync(
		ConcessionRequest request, IReadOnlyList<ConcessionRefundSource> sources, ConcessionRefundPayment? payment = null)
	{
		var actorId = currentUser.GetId();
		var created = new List<FeeRefundRequest>();
		foreach (var group in sources)
		{
			var snapshot = JsonSerializer.Serialize(new
			{
				Source = "ApprovedConcession", request.Id, request.ConcessionPolicyVersionId,
				ReceiptId = group.Receipt.Id,
				Lines = group.Lines.OrderBy(x => x.DueFeeId).Select(x => new
				{
					x.DueFeeId, x.SourceAllocationId, x.Amount
				})
			});
			var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot))).ToLowerInvariant();
			var refund = await feeRefundManager.CreateFromConcessionAsync(request.StudentId,
				request.AcademicYearId, request.StudentFeeStructureId, request.Id,
				group.Receipt.Id, group.Receipt.ReceiptNumber, group.Lines, snapshot, hash,
				actorId, method: payment?.Method,
				details: FeeRefundManager.MapRefundPaymentDetails(payment?.Method, payment?.Details),
				financeFeeAccountId: group.Receipt.FinanceFeeAccountId);
			if (payment != null)
			{
				const string reason = "Automatically approved with the linked concession.";
				await feeRefundManager.ApproveAsync(refund, actorId, reason);
				await feeRefundRepository.StageNewReservationsAsync(refund.Reservations);
				await financeAuditWriter.WriteAsync(refund.AcademicYearId, FinanceAuditEntityTypes.FeeRefund,
					refund.Id, refund.VoucherNumber, FinanceAuditActions.Approve,
					$"Refund {refund.VoucherNumber} approved and its payment allocations reserved.",
					new FinanceAuditStudentContext { StudentId = refund.StudentId }, reason,
					context: new { refund.ConcessionRequestId, refund.OriginalReceiptId, refund.ApprovedAmount,
						Status = refund.Status.ToString(), refund.RefundMethod, AutomaticApproval = true },
					correlationId: $"concession-{request.Id:N}");
				if (payment.ExpenseCategoryId is { } categoryId)
					await LazyServiceProvider.LazyGetRequiredService<FeeRefundAppService>()
						.CompleteConcessionCashPayoutAsync(refund, categoryId);
			}
			created.Add(refund);
		}
		return created;
	}

	private async Task EnsureConcessionRefundReversalAllowedAsync(
		ConcessionRequest request, decimal requestedReversal)
	{
		var refunds = await feeRefundRepository.GetListAsync(x => x.ConcessionRequestId == request.Id);
		if (refunds.Count == 0) return;
		if (requestedReversal != request.GetNetApprovedConcession() ||
			refunds.Any(x => x.Status is not (FeeRefundStatus.Cancelled or FeeRefundStatus.Rejected or FeeRefundStatus.Failed or FeeRefundStatus.Reversed)))
			throw new BusinessException(FinanceConcessionErrorCodes.RefundRequestBlocksReversal)
				.WithData("ConcessionRequestId", request.Id);
	}
}
