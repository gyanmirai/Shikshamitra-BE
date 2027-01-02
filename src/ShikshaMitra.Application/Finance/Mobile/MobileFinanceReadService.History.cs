using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.FeeAdjustment.Aggregates;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.Finance.Fees.Receipts;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Permissions = ShikshaMitra.Finance.Mobile.MobileFinancePermissions;

namespace ShikshaMitra.Finance.Mobile;

public partial class MobileFinanceReadService
{
	[Authorize(Permissions.View)]
	public async Task<MobileFinanceList<MobileFinancePayment>> PaymentsAsync(Guid studentId, Guid academicYearId, int skipCount = 0, int maxResultCount = 20, CancellationToken cancellationToken = default, string? status = null)
	{
		await access.RequireAsync(studentId,academicYearId,cancellationToken:cancellationToken); ValidateOffset(skipCount,maxResultCount);
		var query=(await transactions.GetQueryableAsync()).Where(x=>x.StudentId==studentId&&x.AcademicYearId==academicYearId);
		if(!string.IsNullOrWhiteSpace(status)&&!string.Equals(status,"all",StringComparison.OrdinalIgnoreCase))
		{
			if(string.Equals(status,"Rejected",StringComparison.OrdinalIgnoreCase))status="Reversed";
			if(!Enum.TryParse<FeeCollectionStatus>(status,true,out var filter)||!Enum.IsDefined(filter))throw new BusinessException("Finance:SelfService:InvalidRequest");
			query=query.Where(x=>x.Status==filter);
		}
		var count=await AsyncExecuter.CountAsync(query,cancellationToken);
		var rows=await AsyncExecuter.ToListAsync(query.OrderByDescending(x=>x.CreationTime).ThenBy(x=>x.Id).Skip(skipCount).Take(maxResultCount),cancellationToken);
		return new(await PaymentDtosAsync(rows,studentId,academicYearId,cancellationToken),count)
		{
			PaymentSummary=await PaymentSummaryAsync(studentId,academicYearId,cancellationToken)
		};
	}
	private async Task<MobileFinancePaymentSummary> PaymentSummaryAsync(Guid studentId,Guid yearId,CancellationToken ct)
	{
		// Summary is annual, independent of the requested list page and status filter.
		var paid=await transactions.GetListAsync(x=>x.StudentId==studentId&&x.AcademicYearId==yearId&&x.Status==FeeCollectionStatus.Paid,cancellationToken:ct);
		var ids=paid.Select(x=>x.Id).ToArray();
		var evidence=await methods.GetListAsync(x=>x.StudentId==studentId&&Enumerable.Contains(ids,x.FeeRecordMetadataId),cancellationToken:ct);
		var byPayment=evidence.GroupBy(x=>x.FeeRecordMetadataId).ToDictionary(g=>g.Key,g=>g.Select(x=>x.Amount).ToList());
		return MobileFinanceProjection.PaymentSummary(studentId,yearId,paid.Select(x=>(
			MobileFinanceProjection.PaymentAmount(x.TotalPaidFee,byPayment.GetValueOrDefault(x.Id)??[]),x.Status,DateOnly.FromDateTime(x.CreationTime))));
	}
	private async Task<List<MobileFinancePayment>> PaymentDtosAsync(List<FeeRecordMetadata> rows,Guid studentId,Guid academicYearId,CancellationToken cancellationToken, bool transactionHistory = false)
	{
		var ids=rows.Select(x=>x.Id).ToArray();
		var splits=await methods.GetListAsync(x=>x.StudentId==studentId&&Enumerable.Contains(ids,x.FeeRecordMetadataId),cancellationToken:cancellationToken);
		var documents=await access.IsGrantedAsync(Permissions.ViewReceipts)
			? await receipts.GetListAsync(x=>x.StudentId==studentId&&x.AcademicYearId==academicYearId&&Enumerable.Contains(ids,x.FeeCollectionTransactionId),cancellationToken:cancellationToken)
			: new List<FeePaymentReceipt>();
		var documentMap=await ReceiptDtosAsync(documents,studentId,academicYearId,cancellationToken);
		return rows.Select(x=>new MobileFinancePayment(x.Id,x.ReceiptNumber,DateOnly.FromDateTime(x.CreationTime),
			MobileFinanceProjection.Money(MobileFinanceProjection.PaymentAmount(x.TotalPaidFee,splits.Where(s=>s.FeeRecordMetadataId==x.Id).Select(s=>s.Amount).ToList())),x.Status.ToString(),
			splits.Where(s=>s.FeeRecordMetadataId==x.Id).Select(s=>s.PaymentMethod.ToString()).Distinct().ToList(),
			transactionHistory
				? TransactionReceiptReferences(documents.Where(r => r.FeeCollectionTransactionId == x.Id).Select(r => documentMap[r.Id]).ToList(), x.Status.ToString())
				: documents.Where(r=>r.FeeCollectionTransactionId==x.Id).Select(r=>MobileFinanceProjection.ReceiptReference(documentMap[r.Id])).ToList())).ToList();
	}
	[Authorize(Permissions.ViewReceipts)]
	public async Task<MobileFinanceList<MobileFinanceReceipt>> ReceiptsAsync(Guid studentId, Guid academicYearId, int skipCount = 0, int maxResultCount = 20, CancellationToken cancellationToken = default)
	{
		await access.RequireAsync(studentId,academicYearId,permission:Permissions.ViewReceipts,cancellationToken:cancellationToken); ValidateOffset(skipCount,maxResultCount);
		var query=(await receipts.GetQueryableAsync()).Where(x=>x.StudentId==studentId&&x.AcademicYearId==academicYearId);
		var count=await AsyncExecuter.CountAsync(query,cancellationToken);
		var rows=await AsyncExecuter.ToListAsync(query.OrderByDescending(x=>x.ReceiptDate).ThenBy(x=>x.Id).Skip(skipCount).Take(maxResultCount),cancellationToken);
		var mapped=await ReceiptDtosAsync(rows,studentId,academicYearId,cancellationToken);
		return new(rows.Select(x=>mapped[x.Id]).ToList(),count);
	}
	[Authorize(Permissions.DownloadReceipts)]
	public async Task<byte[]> ReceiptPdfAsync(Guid studentId, Guid academicYearId, Guid receiptId, CancellationToken cancellationToken = default)
	{
		var context=await access.RequireAsync(studentId,academicYearId,permission:Permissions.DownloadReceipts,cancellationToken:cancellationToken);
		var receipt=await receipts.FindAsync(receiptId,cancellationToken:cancellationToken) ?? throw new Volo.Abp.Authorization.AbpAuthorizationException();
		MobileFinanceProjection.RequireReceiptOwnership(receipt,studentId,academicYearId,CurrentTenant.Id);
		if(!await transactions.AnyAsync(x=>x.Id==receipt.FeeCollectionTransactionId&&x.StudentId==studentId&&x.AcademicYearId==academicYearId,cancellationToken:cancellationToken))
			throw new Volo.Abp.Authorization.AbpAuthorizationException();
		// Reuse the official generator without invoking a staff-authorized service or writing a read-time cache.
		return await receiptPdf.GenerateAsync(receipt,context.Student,context.AcademicYears.Single(x=>x.Id==academicYearId),cancellationToken);
	}
	[Authorize]
	public async Task<MobileFinanceRequestPage> RequestsAsync(Guid studentId, Guid academicYearId, string? kind = null, int skipCount = 0, int maxResultCount = 20, CancellationToken cancellationToken = default)
	{
		if (kind is not (null or "concession" or "refund" or "adjustment")) throw new BusinessException("Finance:SelfService:InvalidRequest");
		var required = kind switch { "concession" => Permissions.ViewConcessions, "refund" => Permissions.ViewRefunds,
			"adjustment" => Permissions.ViewAdjustments, _ => Permissions.View };
		var context=await access.RequireAsync(studentId,academicYearId,permission:required,cancellationToken:cancellationToken); ValidateOffset(skipCount,maxResultCount);
		var concession = await access.IsGrantedAsync(Permissions.ViewConcessions);
		var refund = await access.IsGrantedAsync(Permissions.ViewRefunds);
		var adjustment = await access.IsGrantedAsync(Permissions.ViewAdjustments);
		if (!concession && !refund && !adjustment) throw new Volo.Abp.Authorization.AbpAuthorizationException();
		var result=new List<MobileFinanceRequest>();
		MobileFinanceRequestSummary? summary=null;
		if (concession && kind is (null or "concession"))
		{
			if(kind=="concession")summary=MobileFinanceProjection.ConcessionSummary(studentId,academicYearId,await DueRowsAsync(studentId,academicYearId,cancellationToken));
			var repository=LazyServiceProvider.LazyGetRequiredService<IConcessionRequestRepository>();
			var rows=await AsyncExecuter.ToListAsync((await repository.WithDetailsAsync(x=>x.ConcessionFeeHeadMappings,x=>x.ConcessionDueFeeAllocations,x=>x.ConcessionReversals))
				.Where(x=>x.StudentId==studentId&&x.AcademicYearId==academicYearId&&(x.Status!=ConcessionRequestStatus.Draft||x.CreatorId==context.UserId))
				,cancellationToken);
			var edit=context.IsGuardian&&await access.IsGrantedAsync(Permissions.EditConcession);
			var submit=context.IsGuardian&&await access.IsGrantedAsync(Permissions.SubmitConcession);
			var cancel=context.IsGuardian&&await access.IsGrantedAsync(Permissions.CancelConcession);
   var typeIds=rows.Select(x=>x.ConcessionTypeId).Distinct().ToArray();
   var types=await LazyServiceProvider.LazyGetRequiredService<IRepository<ShikshaMitra.Finance.Fees.Settings.ConcessionTypes.ConcessionType,Guid>>().GetListAsync(x=>Enumerable.Contains(typeIds,x.Id),cancellationToken:cancellationToken);
   var typeNames=types.ToDictionary(x=>x.Id,x=>x.Name);
   result.AddRange(rows.Select(x=>new MobileConcessionRequest(x.Id,studentId,academicYearId,typeNames.GetValueOrDefault(x.ConcessionTypeId,string.Empty),
    MobileFinanceProjection.Money(x.GetTotalRequestedConcession()),MobileFinanceProjection.Money(x.GetTotalRequestedConcession()),MobileFinanceProjection.Money(x.GetTotalApprovedConcession()),
    Utc(x.CreationTime),x.Status.ToString(),x.Status.ToString(),x.ConcurrencyStamp,x.CreatorId==context.UserId?ConcessionActions(x.Status,edit,submit,cancel):[],
    context.IsGuardian&&x.CreatorId==context.UserId?x.Remarks:null)));

		}
		if (refund && kind is (null or "refund"))
		{
			var repository=LazyServiceProvider.LazyGetRequiredService<IRepository<FeeRefundRequest,Guid>>();
			var rows=await repository.GetListAsync(x=>x.StudentId==studentId&&x.AcademicYearId==academicYearId&&(x.Status!=FeeRefundStatus.Draft||x.CreatorId==context.UserId),cancellationToken:cancellationToken);
			if(kind=="refund")summary=MobileFinanceProjection.RefundSummary(studentId,academicYearId,rows.Select(x=>(x.ProcessedAmount,x.ReversedAmount,x.Status)));
   var receiptIds=rows.Where(x=>x.OriginalReceiptId.HasValue).Select(x=>x.OriginalReceiptId!.Value).Distinct().ToArray();
   var ownedReceipts=(await receipts.GetListAsync(x=>x.StudentId==studentId&&x.AcademicYearId==academicYearId&&Enumerable.Contains(receiptIds,x.Id),cancellationToken:cancellationToken)).Select(x=>x.Id).ToHashSet();
   result.AddRange(rows.Select(x=>RefundDto(x,context.IsGuardian&&x.CreatorId==context.UserId?x.Reason:null) with {
    OriginalReceiptId=x.OriginalReceiptId.HasValue&&ownedReceipts.Contains(x.OriginalReceiptId.Value)?x.OriginalReceiptId:null,
    OriginalReceiptNumber=x.OriginalReceiptId.HasValue&&ownedReceipts.Contains(x.OriginalReceiptId.Value)?x.OriginalReceiptNumber:null }));

		}
		if (adjustment && kind is (null or "adjustment"))
		{
			var repository=LazyServiceProvider.LazyGetRequiredService<IRepository<FeeAdjustmentRequest,Guid>>();
			var rows=await repository.GetListAsync(x=>x.StudentId==studentId&&x.AcademicYearId==academicYearId,cancellationToken:cancellationToken);
			result.AddRange(rows.Select(x=>new MobileAdjustmentRequest(x.Id,x.Status.ToString(),MobileFinanceProjection.Money(MobileFinanceProjection.LegacyMoney(x.RequestedAmount)),Utc(x.CreationTime),context.IsGuardian&&x.CreatorId==context.UserId?x.Reason:null,[])));
		}
		return new(result.OrderByDescending(x=>x.SortDate).ThenBy(x=>x.Id).Skip(skipCount).Take(maxResultCount).ToList(),result.Count,kind=="concession"?skipCount/maxResultCount+1:null,kind=="concession"?maxResultCount:null,kind=="concession"?(int)Math.Ceiling((decimal)result.Count/maxResultCount):null) { RequestSummary=summary };
	}
	private static string[] ConcessionActions(ConcessionRequestStatus status, bool edit, bool submit, bool cancel) =>
		new[] { status == ConcessionRequestStatus.Draft && edit ? "edit" : null,
			status == ConcessionRequestStatus.Draft && submit ? "submit" : null,
			status is (ConcessionRequestStatus.Draft or ConcessionRequestStatus.Pending) && cancel ? "cancel" : null }
			.Where(x => x != null).Select(x => x!).ToArray();
	private async Task<Dictionary<Guid,MobileFinanceReceipt>> ReceiptDtosAsync(List<FeePaymentReceipt> rows,Guid studentId,Guid yearId,CancellationToken ct)
	{
		var linkIds=rows.SelectMany(x=>new[]{x.LinkedFinalReceiptId,x.LinkedProvisionalReceiptId}).Where(x=>x.HasValue).Select(x=>x!.Value).Distinct().ToArray();
  var linked=(await receipts.GetListAsync(x=>x.StudentId==studentId&&x.AcademicYearId==yearId&&Enumerable.Contains(linkIds,x.Id),cancellationToken:ct)).ToDictionary(x=>x.Id);

		var txIds=rows.Select(x=>x.FeeCollectionTransactionId).Distinct().ToArray();
		var ownedTransactions=(await transactions.GetListAsync(x=>x.StudentId==studentId&&x.AcademicYearId==yearId&&Enumerable.Contains(txIds,x.Id),cancellationToken:ct)).Select(x=>x.Id).ToHashSet();
		return rows.ToDictionary(x=>x.Id,x=>
		{
			var dto=MobileFinanceProjection.Receipt(x);
   return dto with { FeeCollectionTransactionId=ownedTransactions.Contains(x.FeeCollectionTransactionId)?x.FeeCollectionTransactionId:null,
    LinkedFinalReceiptId=x.LinkedFinalReceiptId.HasValue&&linked.ContainsKey(x.LinkedFinalReceiptId.Value)?x.LinkedFinalReceiptId:null,
    LinkedProvisionalReceiptId=x.LinkedProvisionalReceiptId.HasValue&&linked.ContainsKey(x.LinkedProvisionalReceiptId.Value)?x.LinkedProvisionalReceiptId:null,
    LinkedFinalReceiptNumber=x.LinkedFinalReceiptId.HasValue&&linked.TryGetValue(x.LinkedFinalReceiptId.Value,out var final)?final.ReceiptNumber:null,
    LinkedProvisionalReceiptNumber=x.LinkedProvisionalReceiptId.HasValue&&linked.TryGetValue(x.LinkedProvisionalReceiptId.Value,out var provisional)?provisional.ReceiptNumber:null };

		});
	}
 public static MobileRefundRequest RefundDto(FeeRefundRequest x,string? reason) => new(x.Id,x.VoucherNumber,
  MobileFinanceProjection.Money(x.TotalAmount),MobileFinanceProjection.Money(x.CalculatedAmount),MobileFinanceProjection.Money(x.ApprovedAmount),
  MobileFinanceProjection.Money(x.ProcessedAmount),MobileFinanceProjection.Money(x.ReversedAmount),Utc(x.CreationTime),x.SubmittedAt?.UtcDateTime,
  x.Status.ToString(),[],reason,x.OriginalReceiptId,x.OriginalReceiptNumber)
  { RequestOrigin=x.RequestOrigin,RefundMethod=x.RefundMethod };
 private static void ValidateOffset(int skipCount,int maxResultCount)
 { if(skipCount<0||maxResultCount<1||maxResultCount>100)throw new BusinessException("Finance:SelfService:InvalidRequest"); }
	private static DateTimeOffset Utc(DateTime value)=>new(DateTime.SpecifyKind(value,DateTimeKind.Utc));
	private static int Skip(int page,int size)=>(int)Math.Min((long)(page-1)*size,int.MaxValue);
	private static void ValidatePage(int page,int pageSize)
	{
		if(page<1||pageSize<1||pageSize>100) throw new BusinessException("Finance:SelfService:InvalidRequest");
	}
}
