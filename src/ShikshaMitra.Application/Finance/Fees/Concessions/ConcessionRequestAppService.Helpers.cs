using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Concessions.Dtos;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Settings.ConcessionTypes;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using Volo.Abp.Users;

namespace ShikshaMitra.Finance.Fees.Concessions;

public partial class ConcessionRequestAppService
{
	private static readonly JsonSerializerOptions CommandJsonOptions = new(JsonSerializerDefaults.Web);
	private const string StagedDocumentAccessPrefix = "/api/concession-request/staged-documents/";
	private const string StagedDocumentAccessSuffix = "/file";
	private static string BuildDocumentAccessUrl(Guid requestId, Guid documentId) =>
		$"/api/concession-request/{requestId}/documents/{documentId}/file";
	private static string BuildStagedDocumentAccessUrl(Guid uploadId) =>
		$"{StagedDocumentAccessPrefix}{uploadId:D}{StagedDocumentAccessSuffix}";

	private static bool TryParseStagedDocumentAccessUrl(string url, out Guid uploadId)
	{
		uploadId = Guid.Empty;
		if (!url.StartsWith(StagedDocumentAccessPrefix, StringComparison.Ordinal) ||
			!url.EndsWith(StagedDocumentAccessSuffix, StringComparison.Ordinal))
			return false;

		var idText = url[StagedDocumentAccessPrefix.Length..
			^StagedDocumentAccessSuffix.Length];
		return Guid.TryParseExact(idText, "D", out uploadId);
	}

	private async Task EnsureAnyPermissionAsync(params string[] permissions)
	{
		foreach (var permission in permissions)
		{
			if (await AuthorizationService.IsGrantedAsync(permission)) return;
		}

		throw new Volo.Abp.Authorization.AbpAuthorizationException(
			$"Required one of the following permissions: {string.Join(", ", permissions)}");
	}

	private static string ComputeCommandHash(object payload)
	{
		var json = JsonSerializer.Serialize(payload, CommandJsonOptions);
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
	}

	private static string ComputePreviewFingerprint(
		Guid policyVersionId,
		IEnumerable<DueFee> dueFees,
		IEnumerable<ConcessionFeeHeadMapping> mappings)
	{
		var evidence = new
		{
			PolicyVersionId = policyVersionId,
			Dues = dueFees.OrderBy(x => x.Id).Select(x => new
			{
				x.Id,
				x.FeeHeadId,
				OutstandingAmount = x.OutstandingAmount.ToString("G29", CultureInfo.InvariantCulture),
				PaidAmount = x.PaidAmount.ToString("G29", CultureInfo.InvariantCulture),
				RefundedAmount = x.RefundedAmount.ToString("G29", CultureInfo.InvariantCulture),
				NetAmount = x.NetAmount.ToString("G29", CultureInfo.InvariantCulture),
				x.ConcurrencyStamp
			}),
			Mappings = mappings.OrderBy(x => x.FeeHeadId).Select(x => new
			{
				x.FeeHeadId,
				x.UserSpecifiedConcessionAmountType,
				UserSpecifiedConcessionAmountValue = x.UserSpecifiedConcessionAmountValue.ToString("G29", CultureInfo.InvariantCulture),
				FeeHeadConcessionAmount = x.FeeHeadConcessionAmount.ToString("G29", CultureInfo.InvariantCulture)
			})
		};
		return ComputeCommandHash(evidence);
	}

	private async Task<Guid?> FindCommandReplayAsync(string action, string? idempotencyKey, object payload)
	{
		if (string.IsNullOrWhiteSpace(idempotencyKey)) return null;
		var normalizedAction = action.Trim().ToLowerInvariant();
		var normalizedKey = idempotencyKey.Trim();
		var actorId = currentUser.GetId();
		var receipt = await concessionCommandReceiptRepository.FindAsync(x =>
			x.ActorId == actorId && x.Action == normalizedAction && x.IdempotencyKey == normalizedKey);
		if (receipt is null) return null;
		if (!string.Equals(receipt.PayloadHash, ComputeCommandHash(payload), StringComparison.OrdinalIgnoreCase))
			throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.IdempotencyKeyConflict);
		return receipt.ConcessionRequestId;
	}

	private async Task RecordCommandReceiptAsync(
		string action,
		string? idempotencyKey,
		object payload,
		Guid requestId)
	{
		if (string.IsNullOrWhiteSpace(idempotencyKey)) return;
		await concessionCommandReceiptRepository.InsertAsync(new ConcessionCommandReceipt(
			guidGenerator.Create(),
			CurrentTenant.Id,
			requestId,
			currentUser.GetId(),
			action,
			idempotencyKey,
			ComputeCommandHash(payload)), autoSave: false);
	}

	private static void EnsureConcurrencyStamp(ConcessionRequest request, string concurrencyStamp)
	{
		if (string.IsNullOrWhiteSpace(concurrencyStamp))
			throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.ConcurrencyStampRequired);
		if (!string.Equals(request.ConcurrencyStamp, concurrencyStamp, StringComparison.Ordinal))
			throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.ConcurrencyConflict);
	}

	private static void EnsurePendingDecisionStatus(ConcessionRequest request)
	{
		if (request.Status is not (ConcessionRequestStatus.Draft or ConcessionRequestStatus.Pending))
			throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.NotPending)
				.WithData("Status", request.Status.ToString());
	}

	private async Task PromoteDraftToPendingAsync(ConcessionRequest request)
	{
		if (request.Status == ConcessionRequestStatus.Pending) return;

		request.EnsureDraft();
		await concessionRequestManager.ValidateDraftApprovalAsync(request);
		await concessionRequestManager.EnsureBenefitAvailableAsync(request.StudentId, request.ConcessionTypeId, request.AcademicYearId, request.Id);

		request.Submit(Clock.Now);
	}

	private static bool IsConstraintViolation(Exception exception, string constraintName)
	{
		for (var current = exception; current is not null; current = current.InnerException)
		{
			var reportedConstraint = current.GetType().GetProperty("ConstraintName")?.GetValue(current) as string;
			if (string.Equals(reportedConstraint, constraintName, StringComparison.OrdinalIgnoreCase) ||
				current.Message.Contains(constraintName, StringComparison.OrdinalIgnoreCase))
				return true;
		}

		return false;
	}

	private async Task<bool> EnsureDecisionActorAsync(ConcessionRequest request, string decisionPermission)
	{
		if (!currentUser.Id.HasValue)
			throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.ApproverCannotBeRequestor)
				.WithData("Message", "Decision identity is unavailable.");
		if (currentUser.Id == request.CreatorId)
		{
			throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.ApproverCannotBeRequestor)
				.WithData("Message", "The request creator cannot manually approve or reject their own concession request.");
		}
		if (request.Status == ConcessionRequestStatus.Draft)
		{
			var familyDrafts = await financeReviewerAccessService.GetFamilyReviewReceiptsAsync("concession_draft");
			if (await AsyncExecuter.AnyAsync(familyDrafts.Where(entry => entry.EntityId == request.Id &&
				entry.AcademicYearId == request.AcademicYearId && entry.ActorUserId == request.CreatorId)))
				throw new Volo.Abp.Authorization.AbpAuthorizationException("A family concession must be submitted before review.");
		}
		var makerId = request.CreatorId ?? Guid.Empty;
		await financeReviewerAccessService.EnsureReviewerCanDecideAsync(
			makerId, request.StudentId, request.AcademicYearId,
			ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View, decisionPermission,
			requestId: request.Id, familyAction: "concession_submit");
		return false;
	}

	private Task<IQueryable<Guid>> GetVisibleConcessionStudentIdsAsync(Guid academicYearId) =>
		financeScopeAccessService.GetRequestScopedStudentIdsQueryAsync(
			academicYearId, ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.View);

	private async Task EnsureConcessionVisibleAsync(ConcessionRequest request)
	{
		var visible = await GetVisibleConcessionRequestIdsAsync(request.AcademicYearId);
		if (!await AsyncExecuter.AnyAsync(visible.Where(id => id == request.Id)))
			throw new Volo.Abp.Authorization.AbpAuthorizationException(
				"Concession request is outside your Finance scope.");
	}

	internal async Task<IQueryable<Guid>> GetVisibleConcessionRequestIdsAsync(Guid academicYearId)
	{
		var scope = await GetConcessionReadScopeAsync(academicYearId);
		return scope.Visible.Select(request => request.Id);
	}

	private async Task<(IQueryable<ConcessionRequest> Visible, IQueryable<ConcessionRequest> Reviewable)>
		GetConcessionReadScopeAsync(Guid academicYearId, bool? canReviewDrafts = null)
	{
		var studentIds = await GetVisibleConcessionStudentIdsAsync(academicYearId);
		var actorId = CurrentUser.Id;
		var scopedRequests = (await concessionRequestRepository.GetQueryableAsync()).Where(request =>
			request.TenantId == CurrentTenant.Id && request.AcademicYearId == academicYearId &&
			studentIds.Contains(request.StudentId));
		var canReview = canReviewDrafts ?? await CanReviewConcessionsAsync();
		var reviewable = await ApplyConcessionReviewerScopeAsync(scopedRequests, canReview);

		// The branches are disjoint: drafts owned by another actor are visible only
		// through the same independent reviewer checks used for approval decisions.
		var visible = scopedRequests.Where(request =>
			request.Status != ConcessionRequestStatus.Draft || request.CreatorId == actorId);
		if (canReview)
			visible = visible.Concat(reviewable.Where(request => request.Status == ConcessionRequestStatus.Draft));
		return (visible, reviewable);
	}


	internal async Task<(int? Pending, int? Reviewable)> CountDashboardConcessionsAsync(Guid academicYearId,
		bool includePending, bool includeReviewable, (DateTime StartUtc, DateTime EndUtc)? period, CancellationToken cancellationToken,
		(DateTime StartUtc, DateTime EndUtc)? reviewCreatedPeriod = null)
	{
		if (!includePending && !includeReviewable) return default;

		var studentIds = await GetVisibleConcessionStudentIdsAsync(academicYearId);
		var requests = (await concessionRequestRepository.GetQueryableAsync()).Where(request =>
			request.TenantId == CurrentTenant.Id && request.AcademicYearId == academicYearId &&
			studentIds.Contains(request.StudentId));
		int? pending = null;
		if (includePending)
		{
			var open = requests.Where(request => request.Status == ConcessionRequestStatus.Pending);
			if (period is { } range)
				open = open.Where(request => (request.SubmittedOn ?? request.CreationTime) >= range.StartUtc &&
					(request.SubmittedOn ?? request.CreationTime) < range.EndUtc);
			pending = await AsyncExecuter.CountAsync(open, cancellationToken);
		}
		int? reviewable = null;
		if (includeReviewable)
		{
			var reviewIds = await GetReviewableConcessionIdsAsync(academicYearId);
			var reviews = requests.Where(request => reviewIds.Contains(request.Id));
			if (reviewCreatedPeriod is { } range)
				reviews = reviews.Where(request => request.CreationTime >= range.StartUtc && request.CreationTime < range.EndUtc);
			reviewable = await AsyncExecuter.CountAsync(reviews, cancellationToken);
		}
		return (pending, reviewable);
	}

	private async Task<bool> CanReviewConcessionsAsync() =>
		await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Approve) ||
		await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Reject);

	internal async Task<IQueryable<Guid>> GetReviewableConcessionIdsAsync(Guid academicYearId) =>
		await GetReviewableConcessionIdsAsync(academicYearId, await CanReviewConcessionsAsync());

	private async Task<IQueryable<Guid>> GetReviewableConcessionIdsAsync(Guid academicYearId, bool canReview)
	{
		var requests = (await concessionRequestRepository.GetQueryableAsync()).Where(request =>
			request.TenantId == CurrentTenant.Id && request.AcademicYearId == academicYearId);
		return (await ApplyConcessionReviewerScopeAsync(requests, canReview)).Select(request => request.Id);
	}

	private async Task<IQueryable<ConcessionRequest>> ApplyConcessionReviewerScopeAsync(
		IQueryable<ConcessionRequest> requests, bool canReview)
	{
		if (!canReview)
			return requests.Where(_ => false);

		requests = requests.Where(request =>
			request.Status == ConcessionRequestStatus.Draft || request.Status == ConcessionRequestStatus.Pending);

		var scope = await financeReviewerAccessService.GetReportingScopeAsync();
		var familyDrafts = await financeReviewerAccessService.GetFamilyReviewReceiptsAsync("concession_draft");
		requests = requests.Where(request => request.CreatorId != scope.ActorId &&
			(request.Status != ConcessionRequestStatus.Draft ||
			 !familyDrafts.Any(entry => entry.EntityId == request.Id && entry.AcademicYearId == request.AcademicYearId &&
				entry.ActorUserId == request.CreatorId)));
		if (!scope.IsAdmin)
		{
			var familyReceipts = await financeReviewerAccessService.GetFamilyReviewReceiptsAsync("concession_submit");
			var reporteeIds = scope.ReporteeIds;
			requests = requests.Where(request => request.CreatorId.HasValue &&
				(Enumerable.Contains(reporteeIds, request.CreatorId.Value) ||
				 familyReceipts.Any(entry => entry.EntityId == request.Id && entry.AcademicYearId == request.AcademicYearId &&
					entry.ActorUserId == request.CreatorId)));
		}
		return requests;
	}

	private static void EnsureRequiredDocumentsPresent(ConcessionRequest request)
	{
		IReadOnlyList<ConcessionTypeRequirementSnapshot> requirements;
		try
		{
			requirements = JsonSerializer.Deserialize<List<ConcessionTypeRequirementSnapshot>>(
				request.TypeRequirementsSnapshotJson ?? string.Empty, CommandJsonOptions) ?? [];
		}
		catch (JsonException)
		{
			throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.ConfigurationSnapshotInvalid);
		}

		var submittedIds = request.ConcessionRequestDocuments
			.Where(x => x.Status == 1 && !string.IsNullOrWhiteSpace(x.Url))
			.Select(x => x.DocumentId)
			.ToHashSet();
		var missing = requirements.Where(x => x.IsRequired && !submittedIds.Contains(x.DocumentId)).ToList();
		if (missing.Count > 0)
			throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.MissingRequiredDocuments)
				.WithData("DocumentIds", missing.Select(x => x.DocumentId).ToArray());
	}

	private static string GetDocumentSubmissionState(ConcessionApplicationReadRow request)
	{
		try
		{
			var requirements = JsonSerializer.Deserialize<List<ConcessionTypeRequirementSnapshot>>(
				request.TypeRequirementsSnapshotJson ?? string.Empty, CommandJsonOptions) ?? [];
			if (requirements.Count == 0 && string.IsNullOrWhiteSpace(request.TypeRequirementsSnapshotJson))
				return request.Status == ConcessionRequestStatus.Draft ? "NotConfigured" : "NeedsReview";
			var submittedIds = request.SubmittedDocuments
				.Where(x => !string.IsNullOrWhiteSpace(x.Url))
				.Select(x => x.DocumentId)
				.ToHashSet();
			return requirements.Where(x => x.IsRequired).All(x => submittedIds.Contains(x.DocumentId))
				? "Complete" : "DocumentsPending";
		}
		catch (JsonException)
		{
			return "NeedsReview";
		}
	}

	private static List<ConcessionEligibleDueFeeDto> MapEligibleDueFees(
		IEnumerable<DueFee> dueFees,
		IReadOnlyDictionary<Guid, string> feeHeadNames,
		bool includePaid = false) => dueFees
		.OrderBy(x => x.InstallmentSequence.HasValue ? 0 : 1)
		.ThenBy(x => x.InstallmentSequence ?? int.MaxValue)
		.ThenBy(x => x.DemandDate ?? x.CoverageStartDate ?? x.ScheduleDueDate ?? x.DueDate)
		.ThenBy(x => x.Year)
		.ThenBy(x => x.Month)
		.ThenBy(x => x.Id)
		.Select(x => new ConcessionEligibleDueFeeDto
		{
			DueFeeId = x.Id,
			FeeHeadId = x.FeeHeadId,
			FeeHeadName = feeHeadNames.GetValueOrDefault(x.FeeHeadId, string.Empty),
			Month = (int)x.Month,
			Year = x.Year,
			InstallmentLabel = string.IsNullOrWhiteSpace(x.InstallmentName)
				? $"{x.Month} {x.Year}"
				: x.InstallmentName,
			OriginalAmount = x.OriginalAmount,
			PaidAmount = x.PaidAmount,
			ConcessionAmount = x.ConcessionAmount,
			AdjustmentCreditAmount = x.AdjustmentCreditAmount,
			OutstandingAmount = x.OutstandingAmount,
			EligibleConcessionAmount = includePaid
				? Math.Max(0m, x.EffectiveObligationAmount - x.NetAmount) : x.OutstandingAmount,
			Status = x.Status.ToString(),
			ConcurrencyStamp = x.ConcurrencyStamp
		}).ToList();

	private Task<FinanceAuditWriteResult> WriteRequestAuditAsync(
		ConcessionRequest request,
		string action,
		string summary,
		string? reason = null,
		object? context = null) => financeAuditWriter.WriteAsync(
		request.AcademicYearId,
		FinanceAuditEntityTypes.ConcessionRequest,
		request.Id,
		$"Concession request {request.Id:N}",
		action,
		summary,
		student: new FinanceAuditStudentContext { StudentId = request.StudentId },
		reason: reason,
		context: context,
		correlationId: $"concession-{request.Id:N}");

	private async Task<ConcessionApprovalResponseDto> BuildApprovalResponseAsync(ConcessionRequest request)
	{
		var dueFeeIds = request.ConcessionDueFeeAllocations.Select(x => x.DueFeeId).Distinct().ToList();
		var dueFees = dueFeeIds.Count == 0
			? []
			: await dueFeeRepository.GetListAsync(x => dueFeeIds.Contains(x.Id));
		var dueFeeMap = dueFees.ToDictionary(x => x.Id);
		var refunds = await feeRefundRepository.GetListAsync(x => x.ConcessionRequestId == request.Id);
		return new ConcessionApprovalResponseDto
		{
			ConcessionRequestId = request.Id,
			StudentConcessionTypeRequestId = request.Id,
			Status = request.Status,
			StatusName = request.Status.ToString(),
			ApprovedAt = request.GetApprovedOn() ?? request.LastModificationTime ?? request.CreationTime,
			ApproverId = request.GetApprovedBy() ?? Guid.Empty,
			ApproverMessage = request.ApproverMessage,
			TotalApprovedAmount = request.GetTotalApprovedConcession(),
			RefundRequests = refunds.Select(x => new ConcessionRefundReferenceDto
			{
				RefundRequestId = x.Id, VoucherNumber = x.VoucherNumber,
				OriginalReceiptId = x.OriginalReceiptId!.Value,
				Amount = x.CalculatedAmount, Status = x.Status.ToString(), Method = x.RefundMethod
			}).ToList(),
			DueFeeAllocations = request.ConcessionDueFeeAllocations.Select(x =>
			{
				dueFeeMap.TryGetValue(x.DueFeeId, out var dueFee);
				return new ApprovedDueFeeAllocationDto
				{
					DueFeeId = x.DueFeeId,
					FeeHeadId = x.FeeHeadId,
					Month = dueFee is null ? 0 : (int)dueFee.Month,
					Year = dueFee?.Year ?? 0,
					ConcessionAmount = x.ConcessionAmount,
				};
			}).ToList(),
		};
	}

	private static ConcessionRejectionResponseDto BuildRejectionResponse(ConcessionRequest request) => new()
	{
		StudentConcessionTypeRequestId = request.Id,
		Status = request.Status,
		StatusName = request.Status.ToString(),
		RejectedAt = request.GetApprovedOn() ?? request.LastModificationTime ?? request.CreationTime,
		RejectionReason = request.RejectionReason ?? string.Empty,
	};

	private static ConcessionCancellationResponseDto BuildCancellationResponse(ConcessionRequest request) => new()
	{
		StudentConcessionTypeRequestId = request.Id,
		Status = request.Status,
		StatusName = request.Status.ToString(),
		CancelledAt = request.CancelledOn ?? request.LastModificationTime ?? request.CreationTime,
	};

	private static ConcessionReversalResponseDto BuildReversalResponse(
		ConcessionRequest request,
		DateTime reversedAt,
		Guid reversedBy,
		IEnumerable<ConcessionReversal> reversals) => new()
	{
		ConcessionRequestId = request.Id,
		Status = request.Status,
		StatusName = request.Status.ToString(),
		TotalApprovedAmount = request.GetTotalApprovedConcession(),
		TotalReversedAmount = request.GetTotalReversedConcession(),
		NetApprovedAmount = request.GetNetApprovedConcession(),
		ReversedAt = reversedAt,
		ReversedBy = reversedBy,
		Lines = reversals.Select(x => new ConcessionReversalLineDto
		{
			ReversalId = x.Id,
			ConcessionDueFeeAllocationId = x.ConcessionDueFeeAllocationId,
			DueFeeId = x.DueFeeId,
			FeeHeadId = x.FeeHeadId,
			Amount = x.Amount,
		}).ToList(),
	};

    private static List<FeeHeadConcessionInput> MapFeeHeadInputs(IEnumerable<FeeHeadConcessionDto> items) =>
        items.Select(i => new FeeHeadConcessionInput(i.FeeHeadId, (DiscountBasis)i.BasedOn, i.Amount)).ToList();

    private static List<DueFeeConcessionInput> MapDueFeeInputs(IEnumerable<DueFeeConcessionDto> items) =>
        items.Select(i => new DueFeeConcessionInput(i.DueFeeId, i.FeeHeadId, i.Amount)).ToList();

    private async Task<ConcessionRequestDetailDto> MapDetailAsync(ConcessionRequest request)
    {
		var canViewDocuments = await AuthorizationService.IsGrantedAsync(
			ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.ViewDocument);
		var canViewRefunds = await AuthorizationService.IsGrantedAsync(
			ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.View);
		var linkedRefunds = canViewRefunds
			? await feeRefundRepository.GetListAsync(x => x.ConcessionRequestId == request.Id)
			: [];
        var student = await studentRepository.GetForFinanceContextAsync(request.StudentId)
            ?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(Student), request.StudentId);
        var type = await concessionTypeRepository.GetAsync(request.ConcessionTypeId);
        var feeHeadIds = request.ConcessionFeeHeadMappings.Select(m => m.FeeHeadId).ToList();
        var feeHeads = feeHeadIds.Count > 0
            ? await feeHeadRepository.GetListAsync(fh => feeHeadIds.Contains(fh.Id)) : [];
        var feeHeadMap = feeHeads.ToDictionary(fh => fh.Id, fh => fh.Name);
        var policyVersion = await financePolicyVersionRepository.GetAsync(request.ConcessionPolicyVersionId);
        var policy = JsonSerializer.Deserialize<ConcessionPolicySnapshot>(policyVersion.SnapshotJson)
            ?? throw new Volo.Abp.BusinessException(ConcessionPolicyErrorCodes.PolicyVersionNotFound);

		List<ConcessionTypeRequirementSnapshot> requirementSnapshot;
		try
		{
			requirementSnapshot = string.IsNullOrWhiteSpace(request.TypeRequirementsSnapshotJson) &&
				!request.SubmittedOn.HasValue && request.Status is
					(ConcessionRequestStatus.Draft or ConcessionRequestStatus.Rejected or ConcessionRequestStatus.Cancelled)
				? type.ConcessionTypeDocuments.Select(d => new ConcessionTypeRequirementSnapshot(
					d.Id, d.DocumentName, d.IsRequired, d.MaxFileSizeBytes,
					d.AcceptedFormats.Select(format => format.DocumentType).ToList())).ToList()
				: JsonSerializer.Deserialize<List<ConcessionTypeRequirementSnapshot>>(
					request.TypeRequirementsSnapshotJson ?? string.Empty, CommandJsonOptions) ?? [];
		}
		catch (JsonException)
		{
			throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.ConfigurationSnapshotInvalid);
		}
		if (requirementSnapshot.Count == 0 && request.Status == ConcessionRequestStatus.Draft)
		{
			requirementSnapshot = type.ConcessionTypeDocuments.Select(d => new ConcessionTypeRequirementSnapshot(
				d.Id, d.DocumentName, d.IsRequired, d.MaxFileSizeBytes,
				d.AcceptedFormats.Select(format => format.DocumentType).ToList())).ToList();
		}

		var requiredDocs = requirementSnapshot.Select(d => new ConcessionDocumentRequirementDto
		{
			DocumentId = d.DocumentId,
			DocumentName = d.DocumentName,
			IsRequired = d.IsRequired,
			MaxFileSizeBytes = d.MaxFileSizeBytes,
			AcceptedFormats = d.AcceptedFormats.ToList(),
			IsUploaded = request.ConcessionRequestDocuments.Any(rd =>
				rd.DocumentId == d.DocumentId && rd.Status == 1 && !string.IsNullOrWhiteSpace(rd.Url)),
			Url = canViewDocuments && request.ConcessionRequestDocuments.Any(rd =>
				rd.DocumentId == d.DocumentId && rd.Status == 1 && !string.IsNullOrWhiteSpace(rd.Url))
				? BuildDocumentAccessUrl(request.Id, d.DocumentId)
				: null,
		}).ToList();

        return new ConcessionRequestDetailDto
        {
			ConcessionRequestId = request.Id,
			AcademicYearId = request.AcademicYearId,
			StudentId = request.StudentId,
            StudentFeeStructureId = request.StudentFeeStructureId,
            ConcessionPolicyId = request.ConcessionPolicyId,
            ConcessionPolicyVersionId = request.ConcessionPolicyVersionId,
            ConcessionPolicyName = policy.PolicyName,
            ConcessionPolicyCode = policy.PolicyCode,
            ConcessionPolicyVersion = policy.Version,
			AutoCreateRefund = policy.ShouldAutoCreateRefund,
			PaidConcessionAmount = request.GetRemainingPaidConcessionAmounts().Values.Sum(),
			CanCreateRefundRequests = !policy.ShouldAutoCreateRefund && !request.HaveRefundRequestsBeenCreated() &&
				request.Status is ConcessionRequestStatus.Approved or ConcessionRequestStatus.PartiallyReversed &&
				request.GetRemainingPaidConcessionAmounts().Values.Sum() > 0m,
            StudentName = FormatStudentName(student), ConcessionTypeId = request.ConcessionTypeId,
			ConcessionTypeName = request.ConcessionTypeDisplayName ?? request.ConcessionTypeNameSnapshot ?? type.OriginalRequestName ?? type.Name,
			Status = request.Status, StatusName = request.Status.ToString(),
			ConcurrencyStamp = request.ConcurrencyStamp,
			RequesterId = request.CreatorId,
			SubmittedById = request.SubmittedOn.HasValue ? request.CreatorId : null,
			DecidedById = request.GetApprovedBy(),
			SourceRequestId = request.SourceRequestId,
			SubmittedAt = request.SubmittedOn,
			CancellationReason = request.CancellationReason,
            TotalConcessionAmount = request.GetTotalRequestedConcession(),
            TotalRequestedConcessionAmount = request.GetTotalRequestedConcession(),
			TotalApprovedConcessionAmount = request.GetTotalApprovedConcession(),
			TotalReversedConcessionAmount = request.GetTotalReversedConcession(),
			NetApprovedConcessionAmount = request.GetNetApprovedConcession(),
			RefundRequests = linkedRefunds.Select(x => new ConcessionRefundReferenceDto
			{
				RefundRequestId = x.Id, VoucherNumber = x.VoucherNumber,
				OriginalReceiptId = x.OriginalReceiptId!.Value,
				Amount = x.CalculatedAmount, Status = x.Status.ToString(), Method = x.RefundMethod
			}).ToList(),
            Remarks = request.Remarks,
            BoardId = request.GetBoardId(), EducationMediumId = request.GetEducationMediumId(),
            StandardId = request.GetStandardId(), DivisionId = request.GetDivisionId(),
            FeeHeadConcessions = request.ConcessionFeeHeadMappings.Select(m => new FeeHeadConcessionDetailDto
            {
                FeeHeadId = m.FeeHeadId, FeeHeadName = feeHeadMap.GetValueOrDefault(m.FeeHeadId, string.Empty),
                AnnualBaseAmount = m.PreConcessionFeeHeadAmount, BasedOn = (int)m.UserSpecifiedConcessionAmountType,
                Amount = m.UserSpecifiedConcessionAmountValue, DiscountAmount = m.FeeHeadConcessionAmount,
                NetAmount = m.PostConcessionFeeHeadAmount,
            }).ToList(),
            DueFeeConcessions = ConcessionRequestManager.ReadDueFeeEvidence(request)
                .Select(x => new DueFeeConcessionDto
                {
                    DueFeeId = x.DueFeeId, FeeHeadId = x.FeeHeadId, Amount = x.Amount,
                }).ToList(),
            RequiredDocuments = requiredDocs,
            SubmittedDocuments = request.ConcessionRequestDocuments.Select(d => new ConcessionSubmittedDocumentDto
            {
                DocumentId = d.DocumentId,
				DocumentName = requirementSnapshot.FirstOrDefault(ct => ct.DocumentId == d.DocumentId)?.DocumentName ?? string.Empty,
				Url = canViewDocuments && d.Status == 1 && !string.IsNullOrWhiteSpace(d.Url)
					? BuildDocumentAccessUrl(request.Id, d.DocumentId) : string.Empty,
				Status = d.Status,
            }).ToList(),
			DocumentSubmissionState = requiredDocs.Where(x => x.IsRequired).All(x => x.IsUploaded)
				? "Complete" : "DocumentsPending",
			MissingDocumentIds = requiredDocs.Where(x => x.IsRequired && !x.IsUploaded)
				.Select(x => x.DocumentId).ToList(),
            CreatedAt = request.CreationTime,
			AvailableActions = await FilterStaffActionsAsync(
				BuildAvailableActions(request, await CanReviewConcessionAsync(request))),
			Timeline = BuildTimeline(request),
        };
    }

	private async Task<bool> CanReviewConcessionAsync(ConcessionRequest request)
	{
		if (request.Status is not (ConcessionRequestStatus.Draft or ConcessionRequestStatus.Pending))
			return false;
		var reviewable = await GetReviewableConcessionIdsAsync(request.AcademicYearId);
		return await AsyncExecuter.AnyAsync(reviewable.Where(id => id == request.Id));
	}

	private bool IsRequestOwner(ConcessionRequest request) =>
		currentUser.Id.HasValue && request.CreatorId == currentUser.Id;

	private List<string> BuildAvailableActions(ConcessionRequest request, bool canDecide) =>
		BuildAvailableActions(request.Status, request.CreatorId, canDecide);

	private List<string> BuildAvailableActions(ConcessionRequestStatus status, Guid? creatorId, bool canDecide)
	{
		List<string> actions = status switch
		{
			ConcessionRequestStatus.Draft =>
				canDecide ? ["view", "edit", "delete", "upload-document", "cancel", "approve", "reject"] :
				["view", "edit", "delete", "upload-document", "cancel"],
			ConcessionRequestStatus.Pending =>
				canDecide ? ["view", "cancel", "approve", "reject"] : ["view", "cancel"],
			ConcessionRequestStatus.Rejected or ConcessionRequestStatus.Cancelled =>
				["view", "create-replacement"],
			ConcessionRequestStatus.Approved or ConcessionRequestStatus.PartiallyReversed =>
				["view", "reverse"],
			_ => ["view"],
		};
		if (status == ConcessionRequestStatus.Pending && currentUser.Id.HasValue && creatorId == currentUser.Id)
			actions.Add("edit");
		return actions;
	}

	private static Dictionary<string, bool> CreatePageActionGrants() => new(StringComparer.Ordinal);

	private static readonly IReadOnlyDictionary<string, string> StaffActionPermissions = new Dictionary<string, string>
	{
		["edit"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Edit,
		["delete"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Delete,
		["upload-document"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.UploadDocument,
		["cancel"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Cancel,
		["approve"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Approve,
		["reject"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Reject,
		["create-replacement"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Add,
		["reverse"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.Reverse,
	};

	private async Task<List<string>> FilterStaffActionsAsync(
		List<string> actions, Dictionary<string, bool>? pageGrants = null)
	{
		var grantedActions = new List<string> { "view" };
		foreach (var action in actions)
		{
			if (!StaffActionPermissions.TryGetValue(action, out var permission)) continue;
			if (pageGrants == null || !pageGrants.TryGetValue(permission, out var granted))
			{
				granted = await AuthorizationService.IsGrantedAsync(permission);
				if (pageGrants != null) pageGrants[permission] = granted;
			}
			if (granted) grantedActions.Add(action);
		}
		return grantedActions;
	}

	private static List<ConcessionTimelineEventDto> BuildTimeline(ConcessionRequest request)
	{
		var timeline = new List<ConcessionTimelineEventDto>
		{
			new()
			{
				Action = "created",
				Status = ConcessionRequestStatus.Draft,
				ActorId = request.CreatorId,
				OccurredAt = request.CreationTime,
			},
		};
		if (request.SubmittedOn.HasValue)
			timeline.Add(new ConcessionTimelineEventDto
			{
				Action = "submitted",
				Status = ConcessionRequestStatus.Pending,
				ActorId = request.CreatorId,
				OccurredAt = request.SubmittedOn.Value,
			});
		if (request.GetApprovedOn().HasValue && request.Status is
			ConcessionRequestStatus.Approved or ConcessionRequestStatus.PartiallyReversed or
			ConcessionRequestStatus.Reversed or ConcessionRequestStatus.Rejected)
			timeline.Add(new ConcessionTimelineEventDto
			{
				Action = request.Status == ConcessionRequestStatus.Rejected ? "rejected" : "approved",
				Status = request.Status == ConcessionRequestStatus.Rejected
					? ConcessionRequestStatus.Rejected
					: ConcessionRequestStatus.Approved,
				ActorId = request.GetApprovedBy(),
				OccurredAt = request.GetApprovedOn()!.Value,
				Reason = request.Status == ConcessionRequestStatus.Rejected
					? request.RejectionReason : request.ApproverMessage,
				Amount = request.Status == ConcessionRequestStatus.Rejected
					? null : request.GetTotalApprovedConcession(),
			});
		if (request.CancelledOn.HasValue)
			timeline.Add(new ConcessionTimelineEventDto
			{
				Action = "cancelled",
				Status = ConcessionRequestStatus.Cancelled,
				ActorId = request.CancelledBy,
				OccurredAt = request.CancelledOn.Value,
				Reason = request.CancellationReason,
			});
		timeline.AddRange(request.ConcessionReversals.Select(reversal => new ConcessionTimelineEventDto
		{
			Action = "reversed",
			Status = request.Status,
			ActorId = reversal.ReversedBy,
			OccurredAt = reversal.ReversedAt,
			Reason = reversal.Reason,
			Amount = reversal.Amount,
		}));
		return timeline.OrderBy(x => x.OccurredAt).ToList();
	}

	private async Task<List<ConcessionRequestDocument>> ValidateAndBuildDocumentsAsync(
		ConcessionRequest request,
		IEnumerable<UploadConcessionDocumentEntryDto> entries)
	{
		var submitted = entries.ToList();
		if (submitted.Select(x => x.DocumentId).Distinct().Count() != submitted.Count)
			throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.InvalidDocumentSubmission);

		var type = await concessionTypeRepository.GetAsync(request.ConcessionTypeId);
		var requirements = type.ConcessionTypeDocuments.ToDictionary(x => x.Id);
		var result = new List<ConcessionRequestDocument>(submitted.Count);

		foreach (var entry in submitted)
		{
			if (entry.Status != 1 || string.IsNullOrWhiteSpace(entry.Url)
				|| !requirements.TryGetValue(entry.DocumentId, out var requirement))
				throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.InvalidDocumentSubmission);

			const string fileUrlPrefix = "/api/files/";
			var fileUrl = entry.Url.Trim();
			var protectedUrl = BuildDocumentAccessUrl(request.Id, entry.DocumentId);
			if (string.Equals(fileUrl, protectedUrl, StringComparison.Ordinal))
			{
				var existing = request.ConcessionRequestDocuments.FirstOrDefault(x =>
					x.DocumentId == entry.DocumentId && x.Status == 1 && !string.IsNullOrWhiteSpace(x.Url))
					?? throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.InvalidDocumentSubmission);
				result.Add(new ConcessionRequestDocument(
					guidGenerator.Create(), CurrentTenant.Id, request.Id,
					entry.DocumentId, existing.Url, entry.Status));
				continue;
			}
			if (!TryParseStagedDocumentAccessUrl(fileUrl, out var uploadId))
				throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.InvalidDocumentSubmission);

			var upload = await concessionDocumentUploadRepository.FindAsync(uploadId)
				?? throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.DocumentOwnershipMismatch);
			if (!upload.Url.StartsWith(fileUrlPrefix, StringComparison.Ordinal) ||
				upload.Url.Length == fileUrlPrefix.Length)
				throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.InvalidDocumentSubmission);
			var storedFileName = Uri.UnescapeDataString(upload.Url[fileUrlPrefix.Length..]);
			var blob = await fileStorageAppService.GetAsync(storedFileName);
			var extension = Path.GetExtension(blob.FileName).ToLowerInvariant();
			var documentType = extension switch
			{
				".jpg" => ShikshaMitra.Common.DocumentType.Jpg,
				".jpeg" => ShikshaMitra.Common.DocumentType.Jpeg,
				".png" => ShikshaMitra.Common.DocumentType.Png,
				".docx" => ShikshaMitra.Common.DocumentType.Docx,
				".pdf" => ShikshaMitra.Common.DocumentType.Pdf,
				".xlsx" => ShikshaMitra.Common.DocumentType.Xlsx,
				_ => throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.InvalidDocumentSubmission),
			};

			if (!requirement.AcceptedFormats.Any(x => x.DocumentType == documentType)
				|| blob.Content.LongLength > requirement.MaxFileSizeBytes)
				throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.InvalidDocumentSubmission)
					.WithData("DocumentId", requirement.Id);

			try
			{
				FileValidationService.ValidateDocumentFileSignature(blob.Content, extension);
			}
			catch (Volo.Abp.BusinessException)
			{
				throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.InvalidDocumentSubmission)
					.WithData("DocumentId", requirement.Id);
			}

			upload.Attach(
				request.Id,
				currentUser.GetId(),
				request.ConcessionTypeId,
				entry.DocumentId,
				Clock.Now);
			await concessionDocumentUploadRepository.UpdateAsync(upload, autoSave: false);

			result.Add(new ConcessionRequestDocument(
				guidGenerator.Create(), CurrentTenant.Id, request.Id,
				entry.DocumentId, upload.Url, entry.Status));
		}

		return result;
	}

	private async Task<List<ConcessionRequestDocument>> PreserveHiddenDocumentsAsync(
		ConcessionRequest request,
		List<ConcessionRequestDocument> replacements)
	{
		if (await AuthorizationService.IsGrantedAsync(
			ShikshaMitraSubmodulePermissions.Finance.Fees_Concession.ViewDocument))
			return replacements;

		var replacedIds = replacements.Select(x => x.DocumentId).ToHashSet();
		replacements.AddRange(request.ConcessionRequestDocuments
			.Where(x => x.Status == 1 && !string.IsNullOrWhiteSpace(x.Url) && !replacedIds.Contains(x.DocumentId))
			.Select(x => new ConcessionRequestDocument(
				guidGenerator.Create(), CurrentTenant.Id, request.Id, x.DocumentId, x.Url, x.Status)));
		return replacements;
	}

	private async Task ReleaseRemovedDocumentUploadsAsync(
		ConcessionRequest request,
		IReadOnlyCollection<ConcessionRequestDocument> replacements)
	{
		request.EnsureEditable();
		var retainedUrls = replacements.Where(x => !string.IsNullOrWhiteSpace(x.Url))
			.Select(x => x.Url).ToHashSet(StringComparer.Ordinal);
		var removedUrls = request.ConcessionRequestDocuments
			.Where(x => !string.IsNullOrWhiteSpace(x.Url) && !retainedUrls.Contains(x.Url))
			.Select(x => x.Url)
			.Distinct(StringComparer.Ordinal)
			.ToList();
		if (removedUrls.Count == 0) return;

		var uploads = await concessionDocumentUploadRepository.GetListAsync(x =>
			x.ConcessionRequestId == request.Id && removedUrls.Contains(x.Url));
		foreach (var upload in uploads)
		{
			upload.ReleaseFromDraft(request.Id, Clock.Now);
			await concessionDocumentUploadRepository.UpdateAsync(upload, autoSave: false);
		}
	}

    private StudentConcessionRequestItemDto MapStudentItem(
        ConcessionRequest request, ConcessionType? type, Dictionary<Guid, string> feeHeadMap,
		bool canViewDocuments, IReadOnlyList<ConcessionRefundReferenceDto> refundRequests, bool isAdministrator)
    {
		List<ConcessionTypeRequirementSnapshot> requirements;
		try
		{
			requirements = string.IsNullOrWhiteSpace(request.TypeRequirementsSnapshotJson)
				? type?.ConcessionTypeDocuments.Select(d => new ConcessionTypeRequirementSnapshot(
					d.Id, d.DocumentName, d.IsRequired, d.MaxFileSizeBytes,
					d.AcceptedFormats.Select(format => format.DocumentType).ToList())).ToList() ?? []
				: JsonSerializer.Deserialize<List<ConcessionTypeRequirementSnapshot>>(
					request.TypeRequirementsSnapshotJson, CommandJsonOptions) ?? [];
		}
		catch (JsonException)
		{
			throw new Volo.Abp.BusinessException(FinanceConcessionErrorCodes.ConfigurationSnapshotInvalid);
		}

        return new StudentConcessionRequestItemDto
        {
            StudentConcessionTypeRequestId = request.Id, ConcessionTypeId = request.ConcessionTypeId,
            RequesterId = request.CreatorId,
            ConcessionTypeName = request.ConcessionTypeDisplayName ?? request.ConcessionTypeNameSnapshot ?? type?.OriginalRequestName ?? type?.Name ?? string.Empty,
            Status = request.Status,
            TotalAmount = request.GetTotalRequestedConcession(),
            TotalRequestedAmount = request.GetTotalRequestedConcession(),
            TotalApprovedAmount = request.GetTotalApprovedConcession(),
            TotalReversedAmount = request.GetTotalReversedConcession(),
            NetApprovedAmount = request.GetNetApprovedConcession(),
			RefundRequests = refundRequests.ToList(),
			AutoCreateRefund = request.ShouldAutoCreateRefund(),
			PaidConcessionAmount = request.GetRemainingPaidConcessionAmounts().Values.Sum(),
			CanCreateRefundRequests = !request.ShouldAutoCreateRefund() && !request.HaveRefundRequestsBeenCreated() &&
				request.Status is ConcessionRequestStatus.Approved or ConcessionRequestStatus.PartiallyReversed &&
				request.GetRemainingPaidConcessionAmounts().Values.Sum() > 0m,
            FeeHeads = request.ConcessionFeeHeadMappings.Select(m => new FeeHeadConcessionDetailDto
            {
                FeeHeadId = m.FeeHeadId, FeeHeadName = feeHeadMap.GetValueOrDefault(m.FeeHeadId, string.Empty),
                AnnualBaseAmount = m.PreConcessionFeeHeadAmount, BasedOn = (int)m.UserSpecifiedConcessionAmountType,
                Amount = m.UserSpecifiedConcessionAmountValue, DiscountAmount = m.FeeHeadConcessionAmount,
                NetAmount = m.PostConcessionFeeHeadAmount,
            }).ToList(),
            RequiredDocuments = requirements.Select(d => new ConcessionDocumentRequirementDto
            {
                DocumentId = d.DocumentId, DocumentName = d.DocumentName,
				IsRequired = d.IsRequired,
				MaxFileSizeBytes = d.MaxFileSizeBytes,
				AcceptedFormats = d.AcceptedFormats.ToList(),
				IsUploaded = request.ConcessionRequestDocuments.Any(rd => rd.DocumentId == d.DocumentId),
				Url = canViewDocuments && request.ConcessionRequestDocuments.Any(rd =>
					rd.DocumentId == d.DocumentId && rd.Status == 1 && !string.IsNullOrWhiteSpace(rd.Url))
					? BuildDocumentAccessUrl(request.Id, d.DocumentId)
					: null
			}).ToList(),
            CreatedAt = request.CreationTime, UpdatedAt = request.LastModificationTime,
            Message = request.ApproverMessage ?? request.RejectionReason,
			ApprovedAt = request.GetApprovedOn(),
			ConcurrencyStamp = request.ConcurrencyStamp,
			Timeline = BuildTimeline(request),
        };
    }

    private static string FormatStudentName(Student? student) =>
        FormatStudentName(student?.FirstName, student?.MiddleName, student?.LastName);

    private static string FormatStudentName(string? firstName, string? middleName, string? lastName) =>
        string.Join(" ", new[] { firstName, middleName, lastName }.Where(s => !string.IsNullOrWhiteSpace(s)));

}
