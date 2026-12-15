using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Finance.Events;
using ShikshaMitra.Finance.ExternalReceivables;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Receipts;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Data;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EventBus.Distributed;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Fees.Collections;

[RemoteService(false)]
public partial class CollectFeeWorkflow : ApplicationService, ITransientDependency
{
	private readonly IDueFeeRepository dueFeeRepository;
	private readonly IRepository<FeeRecordMetadata, Guid> feeRecordMetadataRepository;
	private readonly IRepository<ChargeCollectionRecord, Guid> chargeCollectionRecordRepository;
	private readonly IRepository<ChargeWaiverApplication, Guid> chargeWaiverRepository;
	private readonly IRepository<FeeHead, Guid> feeHeadRepository;
	private readonly IRepository<Charge, Guid> chargeRepository;
	private readonly IRepository<AcademicYear, Guid> academicYearRepository;
	private readonly IRepository<StudentFeeStructure, Guid> studentFeeStructureRepository;
	private readonly ShikshaMitra.Domain.Finance.Accounts.Settings.FinanceRoutingManager routingManager;
	private readonly ShikshaMitra.Finance.Accounts.AutomaticTransactionManager automaticTransactions;
	private readonly LateFeeBalanceService lateFeeBalanceService;
	private readonly CollectionPolicyResolver policyResolver;
	private readonly FeeCollectionManager feeCollectionManager;
	private readonly FinanceAuditWriter financeAuditWriter;
	private readonly FinanceScopeAccessService financeScopeAccessService;
	private readonly IFeeReceiptPdfGenerator pdfGenerator;
	private readonly FeeReceiptBlobManager blobManager;
	private readonly IDistributedEventBus eventBus;
	private readonly IClock clock;
	private readonly IUnitOfWorkManager unitOfWorkManager;

	public CollectFeeWorkflow(
		IReadOnlyRepository<Student, Guid> studentRepository,
		IDueFeeRepository dueFeeRepository,
		IRepository<FeeRecordMetadata, Guid> feeRecordMetadataRepository,
		IRepository<ChargeCollectionRecord, Guid> chargeCollectionRecordRepository,
		IRepository<ChargeWaiverApplication, Guid> chargeWaiverRepository,
		IRepository<FeeHead, Guid> feeHeadRepository,
		IRepository<Charge, Guid> chargeRepository,
		IRepository<AcademicYear, Guid> academicYearRepository,
		IRepository<StudentFeeStructure, Guid> studentFeeStructureRepository,
		ShikshaMitra.Domain.Finance.Accounts.Settings.FinanceRoutingManager routingManager,
		ShikshaMitra.Finance.Accounts.AutomaticTransactionManager automaticTransactions,
		LateFeeBalanceService lateFeeBalanceService,
		CollectionPolicyResolver policyResolver,
		FeeCollectionManager feeCollectionManager,
		FinanceAuditWriter financeAuditWriter,
		FinanceScopeAccessService financeScopeAccessService,
		IFeeReceiptPdfGenerator pdfGenerator,
		FeeReceiptBlobManager blobManager,
		IDistributedEventBus eventBus,
		IClock clock,
		IUnitOfWorkManager unitOfWorkManager
	)
	{
		_ = studentRepository;
		this.dueFeeRepository = dueFeeRepository;
		this.feeRecordMetadataRepository = feeRecordMetadataRepository;
		this.chargeCollectionRecordRepository = chargeCollectionRecordRepository;
		this.chargeWaiverRepository = chargeWaiverRepository;
		this.feeHeadRepository = feeHeadRepository;
		this.chargeRepository = chargeRepository;
		this.academicYearRepository = academicYearRepository;
		this.studentFeeStructureRepository = studentFeeStructureRepository;
		this.routingManager = routingManager;
		this.automaticTransactions = automaticTransactions;
		this.lateFeeBalanceService = lateFeeBalanceService;
		this.policyResolver = policyResolver;
		this.feeCollectionManager = feeCollectionManager;
		this.financeAuditWriter = financeAuditWriter;
		this.financeScopeAccessService = financeScopeAccessService;
		this.pdfGenerator = pdfGenerator;
		this.blobManager = blobManager;
		this.eventBus = eventBus;
		this.clock = clock;
		this.unitOfWorkManager = unitOfWorkManager;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.Add)]
	public async Task<CollectFeeOutput> CollectFeeAsync(CollectFeeInput input)
	{
		using var serializableUow = unitOfWorkManager.Begin(new AbpUnitOfWorkOptions
			{ IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);
		await EnsureCollectionChargeAccessAsync(input);
		var admissionEntry = input.FinanceFeeAccountId.HasValue;
		var commandFingerprint = ComputeCommandFingerprint(input);
		if (!admissionEntry && input.StudentId.HasValue)
		{
			// Finance's existing Student collection entry joins the same ledger after
			// activation. Preserve its original retry fingerprint for legacy clients.
			var resolvedAccountId = await ResolveCollectionAccountIdAsync(input.StudentId.Value, input.AcademicYearId);
			if (resolvedAccountId.HasValue)
			{
				// Keep the caller's command unchanged, so an in-process retry uses the
				// same legacy fingerprint as a fresh HTTP request.
				input = new CollectFeeInput
				{
					IdempotencyKey = input.IdempotencyKey, StudentId = input.StudentId,
					FinanceFeeAccountId = resolvedAccountId, AcademicYearId = input.AcademicYearId,
					Notes = input.Notes, PaymentConfirmed = input.PaymentConfirmed,
					DueFeePayments = input.DueFeePayments, ChargePayments = input.ChargePayments,
					LateFeePayments = input.LateFeePayments, Payments = input.Payments,
					AutomaticAllocation = input.AutomaticAllocation
				};
			}
		}
		var account = input.FinanceFeeAccountId.HasValue
			? await LazyServiceProvider.LazyGetRequiredService<IRepository<FinanceFeeAccount, Guid>>().GetAsync(input.FinanceFeeAccountId.Value) : null;
		if (account != null)
		{
			await financeScopeAccessService.EnsureFeeCollectionAccountAccessibleAsync(account);
		}
		var idempotencyKey = input.IdempotencyKey.Trim();
		var replay = await feeRecordMetadataRepository.FirstOrDefaultAsync(x =>
			x.TenantId == CurrentTenant.Id && x.IdempotencyKey == idempotencyKey);
		if (replay != null)
		{
			if ((admissionEntry || replay.FinanceFeeAccountId.HasValue) && replay.FinanceFeeAccountId != input.FinanceFeeAccountId)
				throw new BusinessException(AdmissionFeeCollectionErrorCodes.RetryConflict);
			if (replay.FinanceFeeAccountId.HasValue) await financeScopeAccessService.EnsureFeeCollectionAccountAccessibleAsync(account!);
			else await financeScopeAccessService.EnsureFeeCollectionStudentAccessibleAsync(
				replay.StudentId!.Value, replay.AcademicYearId);
			if (!string.Equals(replay.CommandFingerprint, commandFingerprint, StringComparison.Ordinal))
				throw new UserFriendlyException("This retry key was already used for a different fee collection request.",
					code: FeeCollectionErrorCodes.IdempotencyConflict);

			if (string.IsNullOrWhiteSpace(replay.CommandResultJson))
				throw new UserFriendlyException("This fee collection request is still being processed. Please retry shortly.");

			var replayOutput = JsonSerializer.Deserialize<CollectFeeOutput>(replay.CommandResultJson)
				?? throw new UserFriendlyException("The saved fee collection result could not be read.");
			await PopulateSavedReceiptAmountsAsync(replayOutput, replay.Id);
			replayOutput.CollectionReference = replay.ReceiptNumber;
			replayOutput.ReceiptNumber = replayOutput.FeeReceiptNumber ?? replayOutput.ChargeReceiptNumber ?? string.Empty;
			await serializableUow.CompleteAsync();
			return replayOutput;
		}

		var student = await LoadCollectionStudentAsync(input, account, admissionEntry);
		var academicYear = await academicYearRepository.GetAsync(input.AcademicYearId, includeDetails: false);
		var effectivePolicy = await ValidatePaymentChannelPolicyAsync(input);
		var allocationContext = await ValidateAutomaticAllocationAsync(input, account, effectivePolicy);
		var dueFeeContext = await LoadAndValidateDueFeesContextAsync(input);
		var chargeContext = await LoadAndValidateChargesContextAsync(input);
		var lateFees = await ValidateLateFeePaymentsAsync(input, dueFeeContext, preserveAssessment: true);

		var paymentMethods = input.Payments.Select(p => p.PaymentMethod).ToList();
		var received = ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.ToLegacyDouble(
			input.DueFeePayments.Select(row => row.Amount)
				.Concat(input.ChargePayments.Select(row => row.Amount))
				.Concat(input.LateFeePayments.Select(row => row.Amount))
				.Sum(ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.FromLegacyDouble));
		var status = DetermineCollectionStatus(
			input.DueFeePayments, dueFeeContext.DueFeeMap,
			input.ChargePayments, chargeContext.PendingChargeMap,
			paymentMethods, input.PaymentConfirmed ?? true);

		var routing = await PrepareIncomeRoutingAsync(input, dueFeeContext, chargeContext, lateFees.DueFeeMap);
        var dueFeeBeforeSnapshots = BuildDueFeeBeforeSnapshots(input.DueFeePayments, dueFeeContext.DueFeeMap);

		var feeHeadGroups = input.DueFeePayments
			.GroupBy(dfp => dfp.FeeHeadId)
			.Select(g => (FeeHeadId: g.Key, Amount: ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.ToLegacyDouble(
				g.Sum(row => ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.FromLegacyDouble(row.Amount))))).ToList();
		var allAllocations = input.DueFeePayments.Select(dfp => (dfp.DueFeeId, dfp.Amount)).ToList();
		var paymentRows = input.Payments
			.Select(p => (p.PaymentMethod, p.Amount, FeeCollectionManager.MapPaymentDetails(p.PaymentMethod, p.Details)))
			.ToList();
		var receiptLines = CaptureReceiptLines(input, dueFeeContext, chargeContext, lateFees);

		var transaction = await feeCollectionManager.ExecuteCollectionTransactionAsync(
			new FeeCollectionManager.CollectFeeTransactionCommand(
				StudentId: input.StudentId, AcademicYearId: input.AcademicYearId,
				BoardId: account?.BoardId ?? student!.AcademicBoardId ?? Guid.Empty, EducationMediumId: account?.EducationMediumId ?? student!.AcademicMediumId,
				Status: status, ReceivedAmount: received, Notes: input.Notes,
				BankReceiptConfirmed: input.PaymentConfirmed, FeeHeadGroups: feeHeadGroups,
				ChargePayments: input.ChargePayments.Select(cp => (cp.ChargeId, cp.Amount)).ToList(),
				DueFeeAllocations: allAllocations, Payments: paymentRows,
				LateFeeAllocations: input.LateFeePayments.Select(lfp => (lfp.DueFeeId, lfp.Amount)).ToList(),
				IdempotencyKey: idempotencyKey, CommandFingerprint: commandFingerprint, FinanceFeeAccountId: account?.Id,
				ReceiptGrouping: effectivePolicy?.ReceiptGrouping ?? CollectionReceiptGrouping.Separate));
		if (account != null)
		{
			account.RecordPaymentEvidence();
			await LazyServiceProvider.LazyGetRequiredService<IRepository<FinanceFeeAccount, Guid>>().UpdateAsync(account, false);
			await LazyServiceProvider.LazyGetRequiredService<IAdmissionFinanceContextReader>().RecordPaymentEvidenceAsync(account.ApplicationId, account.Id);
		}
		if (allocationContext != null)
			transaction.Metadata.SetProperty("AutomaticAllocation", new
			{
				allocationContext.AllocationBasis, allocationContext.CollectionPolicyId,
				allocationContext.CollectionPolicyVersion, allocationContext.AllocationRevision,
				DueFeeOrder = allocationContext.AllocationDueFeeOrder.Where(input.AutomaticAllocation!.DueFeeIds.Contains).ToArray(),
				input.AutomaticAllocation.ChargeIds
			});

		ShikshaMitra.Application.Finance.Fees.Receipts.ReceiptCollectionSnapshot.Capture(transaction.Metadata, receiptLines);
		ShikshaMitra.Application.Finance.Fees.Receipts.ReceiptCollectionSnapshot.CaptureOrganization(
			transaction.Metadata, account?.MediumStageId ?? student?.AcademicMediumStageId);
		transaction.Metadata.SetProperty("ReceiptPolicy", new
		{
			ReceiptGrouping = (effectivePolicy?.ReceiptGrouping ?? CollectionReceiptGrouping.Separate).ToString(),
			PolicyId = effectivePolicy?.Id, PolicyVersion = effectivePolicy?.Version
		});

		await SaveIncomeRoutingAsync(input, transaction, routing, status != FeeCollectionStatus.InReconciliation, student, account);
		if (!admissionEntry && paymentMethods.All(method => method == PaymentMethodEnum.Cash))
		{
			// Freeze receipt evidence with the payment. The first download renders and caches the PDF.
			var renderer = LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Application.Finance.Fees.Receipts.FeeReceiptPdfGenerator>();
			foreach (var receipt in transaction.Receipts)
				await renderer.CaptureCollectionDocumentAsync(receipt, student, academicYear, account,
					receiptLines, transaction.PaymentRecords!);
		}
		else
		{
			// Flush the retry key before eager PDF storage.
			await CurrentUnitOfWork!.SaveChangesAsync();
			await GenerateAndStoreReceiptPdfsAsync(transaction.Receipts, student, academicYear);
		}

		var (auditEventIds, paymentChangedFields, allocationLines) =
			await WriteAuditTrailAsync(input, received, status, dueFeeContext, dueFeeBeforeSnapshots,
				paymentMethods, transaction, student, account);

		var feeReceipt = transaction.Receipts.FirstOrDefault(r => r.ReceiptScope is FeeReceiptScope.Fee or FeeReceiptScope.Combined);
		var chargeReceipt = transaction.Receipts.FirstOrDefault(r => r.ReceiptScope == FeeReceiptScope.Charge);
		var collectedAt = clock.Now;

		var output = new CollectFeeOutput
		{
			Id = transaction.Metadata.Id, CollectionReference = transaction.ReceiptNumber,
			ReceiptNumber = feeReceipt?.ReceiptNumber ?? chargeReceipt?.ReceiptNumber ?? string.Empty,
			ReceiptGrouping = (effectivePolicy?.ReceiptGrouping ?? CollectionReceiptGrouping.Separate).ToString(),
			FeeReceiptNumber = feeReceipt?.ReceiptNumber, FeeReceiptId = feeReceipt?.Id,
			ChargeReceiptId = chargeReceipt?.Id, ChargeReceiptNumber = chargeReceipt?.ReceiptNumber,
			FeeReceiptAmount = feeReceipt == null ? null : (decimal)feeReceipt.TotalPaidAmount,
			ChargeReceiptAmount = chargeReceipt == null ? null : (decimal)chargeReceipt.TotalPaidAmount,
            FeeReceiptPdfFileName = feeReceipt == null ? null : FeeReceiptPresentation.GetPdfFileName(feeReceipt.ReceiptKind, feeReceipt.ReceiptScope, feeReceipt.ReceiptNumber, feeReceipt.ReceiptDate),
            ChargeReceiptPdfFileName = chargeReceipt == null ? null : FeeReceiptPresentation.GetPdfFileName(chargeReceipt.ReceiptKind, chargeReceipt.ReceiptScope, chargeReceipt.ReceiptNumber, chargeReceipt.ReceiptDate),
			StudentId = input.StudentId, FinanceFeeAccountId = account?.Id, AcademicYearId = input.AcademicYearId,
			TotalAmount = received, ReceivedAmount = received, Status = status,
			CollectedBy = CurrentUser.Id ?? Guid.Empty, CollectedAt = collectedAt, CreatedAt = collectedAt,
			ReceiptUrl = null,
			PaidDueFees = input.DueFeePayments.Select(dfp => new PaidDueFeeInfoDto
			{
				DueFeeId = dfp.DueFeeId, FeeHeadId = dfp.FeeHeadId, AmountPaid = dfp.Amount,
			}).ToList(),
			PaidLateFees = input.LateFeePayments.Select(lfp => new PaidDueFeeInfoDto
			{
				DueFeeId = lfp.DueFeeId,
				FeeHeadId = lateFees.DueFeeMap[lfp.DueFeeId].FeeHeadId,
				AmountPaid = lfp.Amount,
			}).ToList(),
			PaidFeeHeads = transaction.FeeCollectionRecords.Select(r => new PaidFeeHeadInfoDto
			{
				FeeHeadId = r.FeeHeadId,
				FeeHeadName = dueFeeContext.FeeHeadMap[r.FeeHeadId].Name,
				AmountPaid = r.Amount,
			}).ToList(),
			PaidCharges = transaction.ChargeCollectionRecords.Count > 0
				? transaction.ChargeCollectionRecords.Select(r => new PaidChargeInfoDto
				{
					ChargeId = r.ChargeId,
					ChargeName = string.IsNullOrWhiteSpace(chargeContext.ChargeMap[r.ChargeId].ChargeName)
						? chargeContext.ChargeMap[r.ChargeId].PurposeDescription
						: chargeContext.ChargeMap[r.ChargeId].ChargeName,
					AmountPaid = ShikshaMitra.Finance.ExternalReceivables.FinanceMoneyPrecision.ToLegacyDouble(r.Amount),
				}).ToList() : null,
			CorrelationId = $"fc-{transaction.Metadata.Id:N}", AuditEventIds = auditEventIds,
			AuditSummary = new FinanceAuditSummaryDto
			{
				Headline = status == FeeCollectionStatus.InReconciliation
					? "Payment saved as pending verification" : "Fee collected successfully",
				TotalAmount = received, ChangedFields = paymentChangedFields, AllocationLines = allocationLines,
			},
		};

		transaction.Metadata.SetCommandResult(JsonSerializer.Serialize(output));
		await CurrentUnitOfWork!.SaveChangesAsync();

		if (input.StudentId.HasValue && transaction.Receipts.Count > 0)
		{
			var eventKey = status == FeeCollectionStatus.InReconciliation
				? ShikshaMitra.Communication.Notifications.FinanceNotificationEventKeys.PendingVerification
				: ShikshaMitra.Communication.Notifications.FinanceNotificationEventKeys.ReceiptIssued;
			await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.Notifications.FinancePaymentNotificationCapture>()
				.CaptureAsync(eventKey, transaction.Metadata.Id, input.StudentId, CancellationToken.None);
		}

		await eventBus.PublishAsync(new FeeCollectedEto
		{
			FeeCollectionTransactionId = transaction.Metadata.Id,
			StudentId      = input.StudentId,
			FinanceFeeAccountId = account?.Id,
			AcademicYearId = input.AcademicYearId,
			TotalPaidFee   = received,
			Status         = status,
			PaymentMethods = paymentMethods,
			TenantId       = CurrentTenant.Id,
			CollectedAt    = collectedAt,
		});

		Logger.LogInformation(
			"Fee collected for student {StudentId}: receipt {ReceiptNumber}, amount {Amount}, receipts created {ReceiptCount}",
			input.StudentId, transaction.ReceiptNumber, received, transaction.Receipts.Count);

		await serializableUow.CompleteAsync();
		return output;
	}

	private async Task EnsureCollectionChargeAccessAsync(FeeReceiptPreviewInput input)
	{
		var sourceAccess = LazyServiceProvider.LazyGetRequiredService<FinanceChargeSettlementAccessService>();
		await sourceAccess.EnsureLegacySourcesAsync(input.ChargePayments.Select(row => row.ChargeId),
			input.StudentId, input.AcademicYearId, input.FinanceFeeAccountId);
		if (input.AutomaticAllocation != null)
			await sourceAccess.EnsureLegacySourcesAsync(input.AutomaticAllocation.ChargeIds, input.StudentId,
				input.AcademicYearId, input.FinanceFeeAccountId, includesLateFeeSelections: true);
	}

	private async Task<Guid?> ResolveCollectionAccountIdAsync(Guid studentId, Guid academicYearId)
	{
		var assignment = await studentFeeStructureRepository.FindAsync(a => a.StudentId == studentId && a.AcademicYearId == academicYearId);
		return assignment?.FinanceFeeAccountId ??
			(await LazyServiceProvider.LazyGetRequiredService<IRepository<FinanceFeeAccount, Guid>>().FindAsync(a =>
				a.StudentId == studentId && a.AcademicYearId == academicYearId && a.AssignmentSnapshotJson != null))?.Id;
	}

	private async Task<Student?> LoadCollectionStudentAsync(FeeReceiptPreviewInput input, FinanceFeeAccount? account, bool admissionEntry)
	{
		if (account == null) return (await ValidateAndLoadStudentForCollectionAsync(input)).Student;
		if (admissionEntry || !account.StudentFeeStructureId.HasValue)
		{
			var source = await LazyServiceProvider.LazyGetRequiredService<IAdmissionFinanceContextReader>().GetAsync(account.ApplicationId);
			if (!source.CanCollect || source.StudentId != account.StudentId || source.AcademicYearId != account.AcademicYearId)
				throw new BusinessException(AdmissionFeeCollectionErrorCodes.InvalidState);
			var saved = account.AssignmentSnapshotJson == null ? null :
				JsonSerializer.Deserialize<ShikshaMitra.Finance.Fees.StudentFeeAssignment.Dtos.StudentFeeAssignmentPreviewDto>(account.AssignmentSnapshotJson);
			if (saved == null || !AdmissionFeeCollectionAppService.SelectionMatches(source, saved))
				throw new BusinessException(AdmissionFeeCollectionErrorCodes.SelectionChanged);
		}
		return account.StudentId.HasValue
			? await AsyncExecuter.FirstOrDefaultAsync((await LazyServiceProvider.LazyGetRequiredService<IStudentRepository>()
				.GetQueryableWithoutAutoIncludesAsync()).Where(s => s.Id == account.StudentId.Value))
			: null;
	}

	private static string ComputeCommandFingerprint(CollectFeeInput input)
	{
		// Student identity can be linked later. The application's retry fingerprint
		// contains payment facts and its stable Finance account, never the derived link.
		var json = input.FinanceFeeAccountId.HasValue ? input.AutomaticAllocation == null ? JsonSerializer.Serialize(new {
			input.FinanceFeeAccountId, input.AcademicYearId, input.IdempotencyKey, input.Notes, input.PaymentConfirmed,
			input.DueFeePayments, input.ChargePayments, input.LateFeePayments, input.Payments }) : JsonSerializer.Serialize(new {
			input.FinanceFeeAccountId, input.AcademicYearId, input.IdempotencyKey, input.Notes, input.PaymentConfirmed,
			input.DueFeePayments, input.ChargePayments, input.LateFeePayments, input.Payments, input.AutomaticAllocation }) : JsonSerializer.Serialize(input);
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
	}

	private sealed record DueFeeValidationContext(
		Dictionary<Guid, DueFee> DueFeeMap, Dictionary<Guid, FeeHead> FeeHeadMap);

	private sealed record ChargeValidationContext(
		Dictionary<Guid, Charge> ChargeMap, Dictionary<Guid, double> PendingChargeMap,
		Dictionary<Guid, decimal> PayableChargeMap);
}
