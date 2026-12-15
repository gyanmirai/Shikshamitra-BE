using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Common;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts.Dtos;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.Receipts;

[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_InvoiceReceipt.View)]
[RemoteService(false)]
public partial class FeeReceiptAppService : ApplicationService, IFeeReceiptAppService
{
	private readonly IFeePaymentReceiptRepository receiptRepository;
	private readonly FeeReceiptBlobManager blobManager;
	private readonly IFeeReceiptPdfGenerator pdfGenerator;
	private readonly FinanceScopeAccessService financeScopeAccessService;
	private readonly IReadOnlyRepository<AcademicYear, Guid> academicYearRepository;
	private readonly IReadOnlyRepository<EducationBoard, Guid> boardRepository;
	private readonly IReadOnlyRepository<EducationMedium, Guid> mediumRepository;
	private readonly IReadOnlyRepository<Standard, Guid> standardRepository;
	private readonly IReadOnlyRepository<Division, Guid> divisionRepository;
	private readonly IRepository<FeeCollectionDueFeeAllocation, Guid> dueFeeAllocationRepository;
	private readonly IDueFeeRepository dueFeeRepository;

	public FeeReceiptAppService(
		IFeePaymentReceiptRepository receiptRepository,
		FeeReceiptBlobManager blobManager,
		IFeeReceiptPdfGenerator pdfGenerator,
		FinanceScopeAccessService financeScopeAccessService,
		IReadOnlyRepository<Student, Guid> studentRepository,
		IReadOnlyRepository<AcademicYear, Guid> academicYearRepository,
		IReadOnlyRepository<EducationBoard, Guid> boardRepository,
		IReadOnlyRepository<EducationMedium, Guid> mediumRepository,
		IReadOnlyRepository<Standard, Guid> standardRepository,
		IReadOnlyRepository<Division, Guid> divisionRepository,
		IRepository<FeeCollectionDueFeeAllocation, Guid> dueFeeAllocationRepository,
		IDueFeeRepository dueFeeRepository
	)
	{
		this.receiptRepository = receiptRepository;
		this.blobManager = blobManager;
		this.pdfGenerator = pdfGenerator;
		this.financeScopeAccessService = financeScopeAccessService;
		_ = studentRepository;
		this.academicYearRepository = academicYearRepository;
		this.boardRepository = boardRepository;
		this.mediumRepository = mediumRepository;
		this.standardRepository = standardRepository;
		this.divisionRepository = divisionRepository;
		this.dueFeeAllocationRepository = dueFeeAllocationRepository;
		this.dueFeeRepository = dueFeeRepository;
	}

    public async Task<PagedResultDto<FeeReceiptListItemDto>> GetListAsync(
        GetFeeReceiptListInput input,
        CancellationToken cancellationToken = default)
    {
        ValidateListInput(input);
        FinanceClassDivisionFilterValidator.Validate(input);
		var tableQuery = ParseListFilters(input.Filters);
		var hasDisplayFilters = tableQuery.Filters.Any(f => !SqlListFilterColumns.Contains(f.Column));

        var scopedStudentIds = await financeScopeAccessService.GetScopedStudentIdsQueryAsync();
        var scopedAccountIds = await financeScopeAccessService.GetScopedFeeAccountIdsQueryAsync();
        FeeReceiptListFilter CreateFilter(int skip, int take) => new()
        {
            AcademicYearId        = input.AcademicYearId,
            BoardId               = input.BoardId,
            EducationMediumId     = input.EducationMediumId,
            Month                 = input.Month,
            ReceiptKind           = input.ReceiptKind,
            Search                = input.Search,
            StandardId            = input.StandardId,
            DivisionId            = input.DivisionId,
            SkipCount             = skip,
            MaxResultCount        = take,
            ScopedStudentIdsQuery = scopedStudentIds,
            ScopedAccountIdsQuery = scopedAccountIds,
            TableQuery            = tableQuery,
        };

        if (hasDisplayFilters)
        {
            var filterRows = await receiptRepository.GetListFilterRowsAsync(
                CreateFilter(0, 0),
                tableQuery.Filters.Any(f => f.Column == "paymentMethodLabel"),
                cancellationToken);
            var filterItems = filterRows.Select(row => new FeeReceiptListItemDto
            {
                Id = row.Id,
                ReceiptNumber = row.ReceiptNumber,
                ReceiptKind = row.ReceiptKind,
                ReceiptScope = row.ReceiptScope,
                PaymentMethodLabel = row.PaymentMethodLabel,
                VerificationStatus = row.VerificationStatus,
                LinkedFinalReceiptNumber = row.LinkedFinalReceiptNumber,
                TotalPaidAmount = row.TotalPaidAmount,
                ReceiptDate = row.ReceiptDate,
                StudentName = row.StudentName,
                GrNo = row.GrNo,
                GrNumber = row.GrNumber,
                RollNo = row.RollNo,
            }).ToList();
            var matching = tableQuery.Apply(filterItems.AsQueryable(), ListFilterFields).ToList();
            var pageIds = matching.Skip(input.SkipCount).Take(input.MaxResultCount)
                .Select(item => item.Id).ToList();
            if (pageIds.Count == 0)
                return new PagedResultDto<FeeReceiptListItemDto>(matching.Count, []);

            var pageReceipts = await receiptRepository.GetListAsync(
                receipt => pageIds.Contains(receipt.Id), cancellationToken: cancellationToken);
            var positions = pageIds.Select((id, index) => (id, index))
                .ToDictionary(pair => pair.id, pair => pair.index);
            pageReceipts = pageReceipts.OrderBy(receipt => positions[receipt.Id]).ToList();
            return new PagedResultDto<FeeReceiptListItemDto>(matching.Count,
                await LoadReceiptItemsAsync(pageReceipts, cancellationToken));
        }

        var (totalCount, receipts) = await receiptRepository.GetPagedListAsync(
            CreateFilter(input.SkipCount, input.MaxResultCount), cancellationToken);
        if (totalCount == 0)
            return new PagedResultDto<FeeReceiptListItemDto>(0, []);

		return new PagedResultDto<FeeReceiptListItemDto>(totalCount,
			await LoadReceiptItemsAsync(receipts, cancellationToken));
    }

	private async Task<List<FeeReceiptListItemDto>> LoadReceiptItemsAsync(
		List<FeePaymentReceipt> receipts, CancellationToken cancellationToken)
	{

        var accountIds = receipts.Where(r => r.FinanceFeeAccountId.HasValue).Select(r => r.FinanceFeeAccountId!.Value).Distinct().ToList();
        var accountRepository = LazyServiceProvider.LazyGetRequiredService<IReadOnlyRepository<FinanceFeeAccount, Guid>>();
        var accountMap = (await accountRepository.GetListAsync(a => accountIds.Contains(a.Id), cancellationToken: cancellationToken)).ToDictionary(a => a.Id);
        var studentIds = receipts.Select(r => r.StudentId ?? (r.FinanceFeeAccountId is Guid accountId
            ? accountMap.GetValueOrDefault(accountId)?.StudentId : null)).OfType<Guid>().Distinct().ToArray();
        var students = await AsyncExecuter.ToListAsync((await LazyServiceProvider.LazyGetRequiredService<IStudentRepository>()
            .GetQueryableWithoutAutoIncludesAsync()).Where(s => Enumerable.Contains(studentIds, s.Id)), cancellationToken);
        var studentMap = students.ToDictionary(s => s.Id);

        var linkedFinalIds = receipts
            .Where(r => r.LinkedFinalReceiptId.HasValue)
            .Select(r => r.LinkedFinalReceiptId!.Value).Distinct().ToList();
        var linkedFinals   = linkedFinalIds.Count > 0
            ? await receiptRepository.GetListAsync(r => linkedFinalIds.Contains(r.Id))
            : [];
        var linkedFinalMap = linkedFinals.ToDictionary(r => r.Id, r => r.ReceiptNumber);
        var transactionIds = receipts.Select(r => r.FeeCollectionTransactionId).Distinct().ToList();
        var payments = await LazyServiceProvider.LazyGetRequiredService<IReadOnlyRepository<PaymentMethodRecord, Guid>>()
            .GetListAsync(p => transactionIds.Contains(p.FeeRecordMetadataId), cancellationToken: cancellationToken);
        var methodLabels = payments.GroupBy(p => p.FeeRecordMetadataId).ToDictionary(g => g.Key,
            g => string.Join(", ", g.Select(p => p.PaymentMethod).Distinct().OrderBy(m => m)
                .Select(FeeReceiptPresentation.GetPaymentMethodLabel)));

        var items = receipts.Select(r =>
        {
            var account = r.FinanceFeeAccountId.HasValue ? accountMap.GetValueOrDefault(r.FinanceFeeAccountId.Value) : null;
            var student = (r.StudentId ?? account?.StudentId) is Guid studentId ? studentMap.GetValueOrDefault(studentId) : null;
            return new FeeReceiptListItemDto
            {
                Id                         = r.Id,
                ReceiptNumber              = r.ReceiptNumber,
                ReceiptKind                = r.ReceiptKind,
                ReceiptKindLabel           = FeeReceiptPresentation.GetLabel(r.ReceiptKind, r.ReceiptScope),
                PaymentMethodLabel         = methodLabels.GetValueOrDefault(r.FeeCollectionTransactionId, "Not recorded"),
                PdfFileName                = FeeReceiptPresentation.GetPdfFileName(r.ReceiptKind, r.ReceiptScope, r.ReceiptNumber, r.ReceiptDate),
                ReceiptScope               = r.ReceiptScope,
                VerificationStatus         = r.VerificationStatus,
                LinkedFinalReceiptNumber   = r.LinkedFinalReceiptId.HasValue
                    ? linkedFinalMap.GetValueOrDefault(r.LinkedFinalReceiptId.Value)
                    : null,
                TotalPaidAmount            = ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.ToLegacyDouble(r.TotalPaidAmount),
                StudentId                  = r.StudentId,
                FinanceFeeAccountId        = r.FinanceFeeAccountId,
                StudentName                = student != null
                    ? $"{student.FirstName} {student.MiddleName} {student.LastName}".Trim().Replace("  ", " ")
                    : account?.ApplicantName ?? string.Empty,
                GrNo                       = student?.GrNo,
                GrNumber = student?.GrNumber ?? student?.GrNo?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                RollNo                     = student?.RollNo?.ToString(),
                ReceiptDate                = r.ReceiptDate,
                CreationTime               = r.CreationTime,
                HasPdf                     = r.PdfBlobName != null,
                FeeCollectionTransactionId = r.FeeCollectionTransactionId,
            };
        }).ToList();

		return items;
    }

    public async Task<FeeReceiptDetailDto> GetAsync(
        Guid id, CancellationToken cancellationToken = default)
    {
        var receipt = await receiptRepository.GetAsync(id, cancellationToken: cancellationToken)
            ?? throw new UserFriendlyException(FeeReceiptErrorCodes.ReceiptNotFound, "Receipt not found.");
        await financeScopeAccessService.EnsureReceiptAccessibleAsync(receipt, cancellationToken);

        var account = receipt.FinanceFeeAccountId.HasValue
            ? await LazyServiceProvider.LazyGetRequiredService<IReadOnlyRepository<FinanceFeeAccount, Guid>>().GetAsync(receipt.FinanceFeeAccountId.Value, cancellationToken: cancellationToken)
            : null;
        var studentId = receipt.StudentId ?? account?.StudentId;
        var student = studentId.HasValue ? await AsyncExecuter.FirstOrDefaultAsync((await LazyServiceProvider.LazyGetRequiredService<IStudentRepository>()
            .GetQueryableWithoutAutoIncludesAsync()).Where(s => s.Id == studentId.Value), cancellationToken) : null;
        var academicYear = await academicYearRepository.FindAsync(receipt.AcademicYearId, includeDetails: false, cancellationToken: cancellationToken);
        var board        = await AsyncExecuter.FirstOrDefaultAsync((await boardRepository.GetQueryableAsync()).Where(b => b.Id == receipt.BoardId).Select(b => new { b.Type }), cancellationToken);
        var medium       = await AsyncExecuter.FirstOrDefaultAsync((await mediumRepository.GetQueryableAsync()).Where(m => m.Id == receipt.EducationMediumId).Select(m => new { m.Name }), cancellationToken);

        var siblings = await receiptRepository.GetListAsync(
            r => r.FeeCollectionTransactionId == receipt.FeeCollectionTransactionId && r.Id != receipt.Id,
            cancellationToken: cancellationToken);

        FeePaymentReceipt? linkedProvisional = null;
        FeePaymentReceipt? linkedFinal       = null;
        if (receipt.LinkedProvisionalReceiptId.HasValue)
            linkedProvisional = await receiptRepository.FindAsync(
                receipt.LinkedProvisionalReceiptId.Value, cancellationToken: cancellationToken);
        if (receipt.LinkedFinalReceiptId.HasValue)
            linkedFinal = await receiptRepository.FindAsync(
                receipt.LinkedFinalReceiptId.Value, cancellationToken: cancellationToken);

        string? className = null;
        string? division  = null;
        var standardId = account?.StandardId ?? student?.StandardId;
        var divisionId = account?.DivisionId ?? student?.DivisionId;
        if (standardId.HasValue)
        {
            var std = await AsyncExecuter.FirstOrDefaultAsync((await standardRepository.GetQueryableAsync()).Where(s => s.Id == standardId.Value).Select(s => new { s.Name }), cancellationToken);
            className = std?.Name;
        }
        if (divisionId.HasValue)
        {
            var div = await AsyncExecuter.FirstOrDefaultAsync((await divisionRepository.GetQueryableAsync()).Where(d => d.Id == divisionId.Value).Select(d => new { d.Name }), cancellationToken);
            division = div?.Name;
        }

        var allocationDetails = new List<FeeReceiptAllocationLineDto>();
        var paidFeeHeads = new List<FeeReceiptPaidHeadDto>();

        if (receipt.ReceiptScope is FeeReceiptScope.Fee or FeeReceiptScope.Combined)
        {
            var allocations = await dueFeeAllocationRepository.GetListAsync(
                a => a.FeeRecordMetadataId == receipt.FeeCollectionTransactionId,
                cancellationToken: cancellationToken);

            var dueFeeIds = allocations.Select(a => a.DueFeeId).Distinct().ToList();
            var dueFees = dueFeeIds.Count == 0
                ? new List<DueFee>()
                : await dueFeeRepository.GetListAsync(d => dueFeeIds.Contains(d.Id), cancellationToken: cancellationToken);
            var dueFeeMap = dueFees.ToDictionary(d => d.Id);

            allocationDetails = allocations.Select(a =>
            {
                dueFeeMap.TryGetValue(a.DueFeeId, out var dueFee);
                return new FeeReceiptAllocationLineDto
                {
                    DueFeeId = a.DueFeeId,
                    FeeHeadId = dueFee?.FeeHeadId,
                    FeeHeadName = a.FeeHeadName ?? string.Empty,
                    InstallmentLabel = a.InstallmentLabel
                        ?? dueFee?.GetDisplayInstallmentLabel()
                        ?? string.Empty,
                    CoverageStartDate = a.CoverageStartDate ?? dueFee?.CoverageStartDate,
                    CoverageEndDate = a.CoverageEndDate ?? dueFee?.CoverageEndDate,
                    DueDate = a.DueDate ?? dueFee?.ScheduleDueDate,
                    AmountPaid = a.Amount,
                    ScheduleSource = (a.InstallmentLabel != null || dueFee != null)
                        ? (a.ScheduleSource != default
                            ? a.ScheduleSource.ToString()
                            : dueFee?.ScheduleSource.ToString() ?? "Legacy")
                        : "Legacy",
                };
            }).ToList();

            paidFeeHeads = allocationDetails
                .GroupBy(a => new { a.FeeHeadId, a.FeeHeadName })
                .Select(g => new FeeReceiptPaidHeadDto
                {
                    FeeHeadId = g.Key.FeeHeadId ?? Guid.Empty,
                    FeeHeadName = g.Key.FeeHeadName,
                    AmountPaid = g.Sum(x => x.AmountPaid),
                }).ToList();
        }

        var receiptPayments = await LazyServiceProvider.LazyGetRequiredService<IReadOnlyRepository<PaymentMethodRecord, Guid>>()
            .GetListAsync(p => p.FeeRecordMetadataId == receipt.FeeCollectionTransactionId, cancellationToken: cancellationToken);
        var metadata = await LazyServiceProvider.LazyGetRequiredService<IReadOnlyRepository<FeeRecordMetadata, Guid>>()
            .FindAsync(receipt.FeeCollectionTransactionId, cancellationToken: cancellationToken);
        var payerEvidence = FinanceReceiptEvidence.ReadPayer(metadata);
        var settlement = FinanceReceiptEvidence.ReadSettlement(receipt, metadata);
        if (payerEvidence != null && (payerEvidence.Kind == ShikshaMitra.Finance.ExternalReceivables.FinanceExternalPayerKind.Employee
                ? receipt.EmployeeId != payerEvidence.PersonId : receipt.StudentId != payerEvidence.PersonId))
            throw new BusinessException(ShikshaMitra.Library.LibraryFinanceErrorCodes.SourceRequiresReview);
        return new FeeReceiptDetailDto
        {
            Id                             = receipt.Id,
            ReceiptNumber                  = receipt.ReceiptNumber,
            ReceiptKind                    = receipt.ReceiptKind,
            ReceiptKindLabel               = FeeReceiptPresentation.GetLabel(receipt.ReceiptKind, receipt.ReceiptScope),
            PaymentMethodLabel             = receiptPayments.Count == 0 ? "Not recorded" : string.Join(", ", receiptPayments.Select(p => p.PaymentMethod).Distinct().OrderBy(m => m).Select(FeeReceiptPresentation.GetPaymentMethodLabel)),
            PaymentInstruments             = receiptPayments.OrderBy(p => p.CreationTime).Select(MapPaymentInstrument).ToList(),
            PdfFileName                    = FeeReceiptPresentation.GetPdfFileName(receipt.ReceiptKind, receipt.ReceiptScope, receipt.ReceiptNumber, receipt.ReceiptDate),
            ReceiptScope                   = receipt.ReceiptScope,
            VerificationStatus             = receipt.VerificationStatus,
            LinkedProvisionalReceiptId     = receipt.LinkedProvisionalReceiptId,
            LinkedProvisionalReceiptNumber = linkedProvisional?.ReceiptNumber,
            LinkedFinalReceiptId           = receipt.LinkedFinalReceiptId,
            LinkedFinalReceiptNumber       = linkedFinal?.ReceiptNumber,
            TotalPaidAmount                = ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.ToLegacyDouble(receipt.TotalPaidAmount),
			FeePaidAmount = receipt.FeePaidAmount, ChargePaidAmount = receipt.ChargePaidAmount,
			Currency = receipt.Currency,
			SettlementSnapshot = settlement == null ? null : new FeeReceiptSettlementSnapshotDto
			{
				OriginalAmount = settlement.OriginalAmount, SubmittedAmount = settlement.SubmittedAmount,
				SettledAmount = settlement.SettledAmount, PendingVerificationAmount = settlement.PendingVerificationAmount,
				FinancialOutstandingAmount = settlement.FinancialOutstandingAmount, CollectibleAmount = settlement.CollectibleAmount,
				NetWaivedAmount = settlement.NetWaivedAmount
			},
            StudentId                      = receipt.StudentId,
            EmployeeId = receipt.EmployeeId, PayerName = payerEvidence?.Name ?? (student != null
                ? $"{student.FirstName} {student.MiddleName} {student.LastName}".Trim().Replace("  ", " ") : account?.ApplicantName),
            PayerCode = payerEvidence?.Code,
            FinanceFeeAccountId            = receipt.FinanceFeeAccountId,
            StudentName                    = student != null
                ? $"{student.FirstName} {student.MiddleName} {student.LastName}".Trim().Replace("  ", " ")
                : account?.ApplicantName ?? string.Empty,
            GrNo                           = student?.GrNo,
            GrNumber = student?.GrNumber ?? student?.GrNo?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            RollNo                         = student?.RollNo?.ToString(),
            ClassName                      = className,
            Division                       = division,
            AcademicYearId                 = receipt.AcademicYearId,
            BoardId                        = receipt.BoardId,
            EducationMediumId              = receipt.EducationMediumId,
            AcademicYearName               = academicYear?.Name,
            AcademicYearStartDate          = academicYear?.StartDate,
            AcademicYearEndDate            = academicYear?.EndDate,
            BoardName                      = board?.Type.ToString(),
            MediumName                     = medium?.Name,
            ReceiptDate                    = receipt.ReceiptDate,
            CreationTime                   = receipt.CreationTime,
            HasPdf                         = receipt.PdfBlobName != null,
            FeeCollectionTransactionId     = receipt.FeeCollectionTransactionId,
            SiblingReceiptNumber           = siblings.FirstOrDefault()?.ReceiptNumber,
            Remarks                        = receipt.Remarks,
            PaidFeeHeads                   = paidFeeHeads,
            AllocationDetails              = allocationDetails,
        };
    }
}
