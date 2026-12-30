using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;

namespace ShikshaMitra.Finance.Fees.Collections;

public partial class AdmissionFeeCollectionAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_InvoiceReceipt.View)]
	public async Task<PagedResultDto<AdmissionCollectionReceiptDto>> GetReceiptPageAsync(Guid applicationId, PagedResultRequestDto input)
	{
		if (input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100)
			throw new AbpValidationException("The receipt page size must be between 1 and 100.");

		var source = await ContextReader.GetAsync(applicationId);
		var account = await accounts.FindAsync(a => a.TenantId == CurrentTenant.Id &&
			a.ApplicationId == applicationId && a.AcademicYearId == source.AcademicYearId);
		if (account == null) return new(0, []);
		await scope.EnsureFeeAccountAccessibleAsync(account);
		await scope.EnsureCollectionYearAccessibleAsync(account.AcademicYearId);

		if (!source.StructureId.HasValue) return new(0, []);
		if (account.AssignmentSnapshotJson == null || !SelectionMatches(source, ReadAssignment(account)))
		{
			if (account.HasPaymentEvidence) throw new BusinessException(AdmissionFeeCollectionErrorCodes.SelectionChanged);
			return new(0, []);
		}

		var query = await ReceiptQueryAsync(account);
		var receiptRows = await AsyncExecuter.ToListAsync(ProjectReceiptRows(query.Skip(input.SkipCount).Take(input.MaxResultCount)));
		var total = receiptRows.Count < input.MaxResultCount && (input.SkipCount == 0 || receiptRows.Count > 0)
			? (long)input.SkipCount + receiptRows.Count : await AsyncExecuter.LongCountAsync(query);
		if (receiptRows.Count == 0) return new(total, []);
		var transactionIds = receiptRows.Select(r => r.FeeCollectionTransactionId).Distinct().ToArray();
		var transactions = await AsyncExecuter.ToListAsync((await Transactions.GetQueryableAsync()).Where(t => Enumerable.Contains(transactionIds, t.Id) &&
			t.TenantId == account.TenantId && t.AcademicYearId == account.AcademicYearId &&
			(t.FinanceFeeAccountId == account.Id ||
			t.FinanceFeeAccountId == null && account.StudentId.HasValue && t.StudentId == account.StudentId))
			.Select(t => new CollectionTransactionStatus(t.Id, t.Status)));
		return new(total, await MapReceiptsAsync(receiptRows, transactions));
	}

	private async Task<IOrderedQueryable<FeePaymentReceipt>> ReceiptQueryAsync(FinanceFeeAccount account) =>
		(await Receipts.GetQueryableAsync())
			.Where(r => r.TenantId == account.TenantId && r.AcademicYearId == account.AcademicYearId &&
				r.EmployeeId == null && r.LinkedFinalReceiptId == null &&
				(r.FinanceFeeAccountId == account.Id && (r.StudentId == null || r.StudentId == account.StudentId) ||
				r.FinanceFeeAccountId == null && account.StudentId.HasValue && r.StudentId == account.StudentId))
			.OrderByDescending(r => r.ReceiptDate)
			.ThenByDescending(r => r.CreationTime)
			.ThenByDescending(r => r.Id);

	private sealed record CollectionTransactionStatus(Guid Id, FeeCollectionStatus Status);
	private sealed record CollectionReceiptRow(Guid Id, Guid FeeCollectionTransactionId, string ReceiptNumber,
		decimal TotalPaidAmount, FeeReceiptScope ReceiptScope, DateTime CreationTime, FeeReceiptVerificationStatus VerificationStatus);

	private static IQueryable<CollectionReceiptRow> ProjectReceiptRows(IQueryable<FeePaymentReceipt> query) =>
		query.Select(r => new CollectionReceiptRow(r.Id, r.FeeCollectionTransactionId, r.ReceiptNumber,
			r.TotalPaidAmount, r.ReceiptScope, r.CreationTime, r.VerificationStatus));

	private async Task<List<AdmissionCollectionReceiptDto>> MapReceiptsAsync(
		IReadOnlyList<CollectionReceiptRow> receiptRows, IReadOnlyList<CollectionTransactionStatus> transactions)
	{
		if (receiptRows.Count == 0) return [];
		var transactionIds = receiptRows.Select(r => r.FeeCollectionTransactionId).Distinct().ToArray();
		var methods = (await AsyncExecuter.ToListAsync((await PaymentMethods.GetQueryableAsync())
			.Where(p => Enumerable.Contains(transactionIds, p.FeeRecordMetadataId))
			.Select(p => new { p.FeeRecordMetadataId, p.PaymentMethod })))
			.ToLookup(p => p.FeeRecordMetadataId, p => p.PaymentMethod.ToString());
		var statuses = transactions.ToDictionary(t => t.Id, t => t.Status);

		return receiptRows.Select(r => new AdmissionCollectionReceiptDto
		{
			Id = r.Id,
			ReceiptNumber = r.ReceiptNumber,
			Amount = r.TotalPaidAmount,
			Scope = r.ReceiptScope == FeeReceiptScope.Charge ? "charge" : "fee",
			CollectedAt = new DateTimeOffset(DateTime.SpecifyKind(r.CreationTime, DateTimeKind.Utc)),
			Status = r.VerificationStatus == FeeReceiptVerificationStatus.Rejected ? "reversed" :
				statuses.GetValueOrDefault(r.FeeCollectionTransactionId) switch
				{
					FeeCollectionStatus.InReconciliation => "pendingVerification",
					FeeCollectionStatus.Reversed => "reversed",
					_ => "confirmed"
				},
			PaymentMethods = methods[r.FeeCollectionTransactionId].Distinct().ToList()
		}).ToList();
	}
}
