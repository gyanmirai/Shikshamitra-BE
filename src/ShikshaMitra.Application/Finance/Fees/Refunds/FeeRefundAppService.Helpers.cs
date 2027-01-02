using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Finance.Fees.FeeRefund.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Constants.Permissions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.FeeRefund;

public partial class FeeRefundAppService
{
    private async Task<Dictionary<Guid, FeeCollectionStatus>> GetRefundCollectionStatusesAsync(List<DueFee> dues)
    {
        var dueIds = dues.Select(due => due.Id).ToList();
        var transactions = await collectionRepository.GetQueryableAsync();
        var allocations = await allocationRepository.GetQueryableAsync();
        var reconciliationIds = transactions.Where(transaction => transaction.Status == FeeCollectionStatus.InReconciliation)
            .Select(transaction => transaction.Id);
        var reconciliationRows = await AsyncExecuter.ToListAsync(allocations.Where(allocation =>
            dueIds.Contains(allocation.DueFeeId) && reconciliationIds.Contains(allocation.FeeRecordMetadataId)));
        var reconciliation = reconciliationRows.GroupBy(allocation => allocation.DueFeeId)
            .ToDictionary(group => group.Key, group => group.Sum(allocation => allocation.Amount));
        var today = Clock.Now;
        return dues.ToDictionary(due => due.Id, due => due.GetOptionalServiceCancellationAmount() > 0m
            ? FeeCollectionStatus.Cancelled
            : DueFeeCollectionStatusResolver.Resolve(due, today, reconciliation.GetValueOrDefault(due.Id)));
    }

	private sealed class RefundStudentSummary
	{
		public Guid Id { get; init; }
		public Guid? AcademicYearId { get; init; }
		public string? FirstName { get; init; }
		public string? MiddleName { get; init; }
		public string? LastName { get; init; }
		public string? GrNumber { get; init; }
		public int? GrNo { get; init; }
		public int? RollNo { get; init; }
		public Guid? StandardId { get; init; }
		public Guid? DivisionId { get; init; }
		public string? StandardName { get; init; }
		public string? DivisionName { get; init; }
		public string? PrimaryContactNo { get; init; }
		public Guid? AcademicBoardId { get; init; }
		public string? BoardName { get; init; }
		public Guid AcademicMediumId { get; init; }
		public string? AcademicMediumName { get; init; }
	}

	private async Task<Dictionary<Guid, RefundStudentSummary>> BuildStudentMapAsync(IEnumerable<Guid?> studentIds)
	{
		var ids = studentIds.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
		if (ids.Count == 0) return [];
		var students = await AsyncExecuter.ToListAsync((await studentRepository.GetQueryableAsync())
			.Where(s => ids.Contains(s.Id))
			.Select(s => new RefundStudentSummary
			{
				Id = s.Id, AcademicYearId = s.AcademicYearId, FirstName = s.FirstName, MiddleName = s.MiddleName,
				LastName = s.LastName, GrNumber = s.GrNumber, GrNo = s.GrNo, RollNo = s.RollNo,
				StandardId = s.StandardId, DivisionId = s.DivisionId,
				StandardName = s.Standard == null ? null : s.Standard.Name,
				DivisionName = s.Division == null ? null : s.Division.Name,
				PrimaryContactNo = s.ContactDetail == null ? null : s.ContactDetail.PrimaryContactNo,
				AcademicBoardId = s.AcademicBoardId,
				BoardName = s.AcademicBoard == null ? null : s.AcademicBoard.Type.ToString(),
				AcademicMediumId = s.AcademicMediumId,
				AcademicMediumName = s.AcademicMedium == null ? null : s.AcademicMedium.Name
			}));
		return students.ToDictionary(s => s.Id);
	}

	private sealed class RefundYearPlacement
	{
		public Guid StudentId { get; init; }
		public Guid AcademicYearId { get; init; }
		public Guid BoardId { get; init; }
		public string BoardName { get; init; } = "";
		public Guid MediumId { get; init; }
		public string MediumName { get; init; } = "";
		public Guid StandardId { get; init; }
		public string StandardName { get; init; } = "";
		public Guid? DivisionId { get; init; }
		public string? DivisionName { get; init; }
		public int? RollNumber { get; init; }
	}

	private async Task<Dictionary<(Guid StudentId, Guid YearId), RefundYearPlacement>> BuildRefundYearPlacementsAsync(
		IEnumerable<FeeRefundRequest> requests, Dictionary<Guid, RefundStudentSummary> students)
	{
		var historic = requests.Where(r => r.StudentId.HasValue &&
			students.GetValueOrDefault(r.StudentId.Value)?.AcademicYearId != r.AcademicYearId).ToArray();
		if (historic.Length == 0) return [];
		var studentIds = historic.Select(r => r.StudentId!.Value).Distinct().ToArray();
		var yearIds = historic.Select(r => r.AcademicYearId).Distinct().ToArray();
		var enrollments = await LazyServiceProvider.LazyGetRequiredService<IRepository<StudentEnrollment, Guid>>().GetQueryableAsync();
		var standards = await LazyServiceProvider.LazyGetRequiredService<IRepository<Standard, Guid>>().GetQueryableAsync();
		var divisions = await LazyServiceProvider.LazyGetRequiredService<IRepository<Division, Guid>>().GetQueryableAsync();
		var placements = await AsyncExecuter.ToListAsync(
			from enrollment in enrollments
			join standard in standards on enrollment.StandardId equals (Guid?)standard.Id
			join division in divisions on enrollment.DivisionId equals (Guid?)division.Id into divisionMatches
			from division in divisionMatches.DefaultIfEmpty()
			where studentIds.Contains(enrollment.StudentId) && yearIds.Contains(enrollment.AcademicYearId) &&
				standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == enrollment.AcademicYearId
			select new RefundYearPlacement
			{
				StudentId = enrollment.StudentId, AcademicYearId = enrollment.AcademicYearId,
				BoardId = standard.EducationMediumStage.EducationMedium.EducationBoardId,
				BoardName = standard.EducationMediumStage.EducationMedium.EducationBoard.Type.ToString(),
				MediumId = standard.EducationMediumStage.EducationMediumId,
				MediumName = standard.EducationMediumStage.EducationMedium.Name,
				StandardId = standard.Id, StandardName = standard.Name,
				DivisionId = enrollment.DivisionId, DivisionName = division == null ? null : division.Name,
				RollNumber = enrollment.RollNumber
			});
		return placements.GroupBy(p => (p.StudentId, p.AcademicYearId))
			.ToDictionary(g => g.Key, g => g.First());
	}

	private static void ApplyRefundYearPlacement(FeeRefundRequestDto dto, FeeRefundRequest request,
		Dictionary<(Guid StudentId, Guid YearId), RefundYearPlacement> placements)
	{
		if (!request.StudentId.HasValue ||
			!placements.TryGetValue((request.StudentId.Value, request.AcademicYearId), out var placement)) return;
		dto.BoardId = placement.BoardId;
		dto.BoardName = placement.BoardName;
		dto.EducationMediumId = placement.MediumId;
		dto.EducationMediumName = placement.MediumName;
		dto.StandardId = placement.StandardId;
		dto.StandardName = placement.StandardName;
		dto.DivisionId = placement.DivisionId;
		dto.DivisionName = placement.DivisionName;
		dto.StudentRollNo = placement.RollNumber;
	}

	private async Task<Dictionary<Guid, FinanceFeeAccount>> BuildAccountMapAsync(IEnumerable<Guid?> accountIds)
	{
		var ids = accountIds.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
		if (ids.Count == 0) return [];
		return (await accountRepository.GetListAsync(x => ids.Contains(x.Id))).ToDictionary(x => x.Id);
	}

	private async Task<Dictionary<Guid, AcademicYear>> BuildYearMapAsync(IEnumerable<Guid> yearIds)
	{
		var ids = yearIds.Distinct().ToList();
		if (ids.Count == 0) return [];
		return (await academicYearRepository.GetListAsync(x => ids.Contains(x.Id))).ToDictionary(x => x.Id);
	}

	private static FeeRefundRequestDto MapToDto(FeeRefundRequest r, Dictionary<Guid, RefundStudentSummary> studentMap,
		Dictionary<Guid, FinanceFeeAccount> accountMap, Dictionary<Guid, AcademicYear> yearMap,
		Dictionary<Guid, string>? sourceReceipts = null)
	{
		var student = r.StudentId.HasValue ? studentMap.GetValueOrDefault(r.StudentId.Value) : null;
		var account = r.FinanceFeeAccountId.HasValue ? accountMap.GetValueOrDefault(r.FinanceFeeAccountId.Value) : null;
		var year = yearMap.GetValueOrDefault(r.AcademicYearId);
		var isLegacy = !r.RefundPolicyVersionId.HasValue && !r.ConcessionRequestId.HasValue;
		var policy = string.IsNullOrWhiteSpace(r.PolicySnapshotJson)
			? null : JsonSerializer.Deserialize<RefundPolicySnapshot>(r.PolicySnapshotJson);
		var legacyFinancialAmount = isLegacy && r.Status == FeeRefundStatus.Approved ? r.TotalAmount : 0m;
		var fullName = student is null ? account?.ApplicantName ?? string.Empty
			: string.Join(" ", new[] { student.FirstName, student.MiddleName, student.LastName }
				.Where(p => !string.IsNullOrWhiteSpace(p)));

		return new FeeRefundRequestDto
		{
			Id = r.Id, ConcurrencyStamp = r.ConcurrencyStamp, StudentId = r.StudentId, EmployeeId = r.EmployeeId,
			FinanceExternalSourceLinkId = r.FinanceExternalSourceLinkId, PayerName = fullName,
			FinanceFeeAccountId = r.FinanceFeeAccountId, AcademicYearId = r.AcademicYearId,
			AcademicYearName = year?.Name,
			AcademicYearStartDate = year == null ? null : DateTime.SpecifyKind(year.StartDate, DateTimeKind.Utc),
			AcademicYearEndDate = year == null ? null : DateTime.SpecifyKind(year.EndDate, DateTimeKind.Utc),
			Status = r.Status, WorkflowVersion = r.WorkflowVersion,
			ReplacesRefundRequestId = r.ReplacesRefundRequestId,
			VoucherNumber = r.VoucherNumber, TotalAmount = r.TotalAmount,
			CalculatedAmount = isLegacy ? r.TotalAmount : r.CalculatedAmount,
			StudentFeeStructureId = r.StudentFeeStructureId, RefundPolicyId = r.RefundPolicyId,
			RefundPolicyVersionId = r.RefundPolicyVersionId, RefundPolicyName = policy?.PolicyName,
			ConcessionRequestId = r.ConcessionRequestId,
			OriginalReceiptId = r.OriginalReceiptId,
			OriginalReceiptNumber = r.OriginalReceiptNumber, Currency = string.IsNullOrWhiteSpace(r.Currency) ? "INR" : r.Currency,
			SourceReceipts = r.Lines.Select(line => line.SourceReceiptId).Where(id => id.HasValue)
				.Select(id => id!.Value).DefaultIfEmpty(r.OriginalReceiptId ?? Guid.Empty).Where(id => id != Guid.Empty)
				.Distinct().Select(id => new RefundSourceReceiptDto { ReceiptId = id,
					ReceiptNumber = sourceReceipts?.GetValueOrDefault(id) ?? (id == r.OriginalReceiptId ? r.OriginalReceiptNumber : null) ?? "Unavailable" }).ToList(),
			ApprovedAmount = isLegacy ? legacyFinancialAmount : r.ApprovedAmount,
			ProcessedAmount = isLegacy ? legacyFinancialAmount : r.ProcessedAmount, ReversedAmount = r.ReversedAmount,
			ExpenseCategoryId = r.ExpenseCategoryId, PayingBankAccountId = r.PayingBankAccountId,
            ExpenseCategoryName = r.ExpenseCategoryName, PayingBankLabel = r.PayingBankLabel,
            DefaultExpenseCategoryId = policy?.ExpenseCategoryId,
            DefaultPayingBankAccountId = policy?.DefaultPayingBankAccountId,
            AllowedPayoutMethods = (r.ConcessionRequestId.HasValue
                ? Enum.GetValues<RefundPayoutMethod>()
                : policy?.AllowedPayoutMethods ?? []).Select(ToPayoutMethodLabel).ToList(),
            RequestOrigin = r.RequestOrigin, RefundMethod = r.RefundMethod, PaymentDetails = MaskPaymentDetails(MapRefundPaymentDetailsToDict(r.RefundPaymentDetails)),
			Reason = r.Reason, ApproverNotes = r.ApproverNotes,
			ProcessedByUserId = r.ProcessedByUserId, ProcessedAt = r.ProcessedAt,
			CreationTime = r.CreationTime, SubmittedAt = r.SubmittedAt, ReviewStartedAt = r.ReviewStartedAt,
			ReversedAt = r.ReversedAt, FailureReason = r.FailureReason, ReversalReason = r.ReversalReason,
			AvailableActions = isLegacy ? [] : GetAvailableActions(r),
			Lines = r.Lines.Select(l => new FeeRefundLineDto { Id = l.Id, DueFeeId = l.DueFeeId, ChargeId = l.ChargeId, LateFeeDueFeeId = l.LateFeeDueFeeId,
				SourceAllocationId = l.SourceAllocationId, SourceReceiptId = l.SourceReceiptId,
				FeeHeadId = l.FeeHeadId, FeeHeadName = l.FeeHeadName, InstallmentLabel = l.InstallmentLabel,
				SettledPaidAmount = l.SettledPaidAmount, Amount = l.Amount,
				CalculatedAmount = isLegacy ? l.Amount : l.CalculatedAmount,
				ApprovedAmount = isLegacy && r.Status == FeeRefundStatus.Approved ? l.Amount : l.ApprovedAmount,
				ProcessedAmount = isLegacy && r.Status == FeeRefundStatus.Approved ? l.Amount : l.ProcessedAmount,
				ReversedAmount = l.ReversedAmount }).ToList(),
			Settlements = r.Settlements.OrderBy(x => x.AttemptNumber).Select(x => new FeeRefundSettlementDto
			{ Id = x.Id, AttemptNumber = x.AttemptNumber, Status = x.Status, Method = x.Method,
				Amount = x.Amount, SettlementDate = x.SettlementDate,
				ExternalReference = x.ExternalReference == null ? null : Mask(x.ExternalReference),
				FailureReason = x.FailureReason, BankAccountId = x.BankAccountId,
				EvidenceReference = x.EvidenceReference, VerifiedByUserId = x.VerifiedByUserId,
				VerifiedAt = x.VerifiedAt }).ToList(),
			StudentName = fullName, StudentGrNo = student?.GrNo, StudentRollNo = student?.RollNo,
			StudentGrNumber = string.IsNullOrWhiteSpace(student?.GrNumber) ? student?.GrNo?.ToString() : student.GrNumber,
			StandardId = student?.StandardId ?? account?.StandardId, DivisionId = student?.DivisionId ?? account?.DivisionId,
			StandardName = student?.StandardName, DivisionName = student?.DivisionName,
			StudentContactNo = student?.PrimaryContactNo,
			BoardId = student?.AcademicBoardId ?? account?.BoardId, BoardName = student?.BoardName,
			EducationMediumId = student?.AcademicMediumId ?? account?.EducationMediumId, EducationMediumName = student?.AcademicMediumName,
		};
	}

	private static List<string> GetAvailableActions(FeeRefundRequest request)
	{
		if (request.WorkflowVersion == 1)
			return request.Status switch
			{
				FeeRefundStatus.Submitted when request.CanEdit => ["edit", "approve", "reject"],
				FeeRefundStatus.Submitted => ["approve", "reject"],
				FeeRefundStatus.Approved => ["recordPayout"],
				FeeRefundStatus.Failed => ["createReplacement"],
				FeeRefundStatus.Processed when request.RefundMethod != "Cash" => ["returnPayout"],
				_ => []
			};
		return request.Status switch
		{
		FeeRefundStatus.Draft => ["edit", "delete", "submit", "cancel"],
		FeeRefundStatus.Submitted => ["startReview", "approve", "reject", "cancel"],
		FeeRefundStatus.UnderReview => ["approve", "reject", "cancel"],
		FeeRefundStatus.Approved => ["process", "cancel"],
		FeeRefundStatus.Failed => ["retryProcessing", "cancel"],
		FeeRefundStatus.Processed => ["reverse"],
		_ => []
		};
	}

	private sealed class RefundActionCheckCache
	{
		public Dictionary<string, bool> Grants { get; } = new(StringComparer.Ordinal);
		public Dictionary<Guid, bool> CanDecide { get; init; } = [];
	}

	private bool IsRefundRequester(FeeRefundRequest request) =>
		CurrentUser.Id is Guid actorId && (request.CreatorId ?? request.SubmittedByUserId) == actorId;

	private sealed class RefundReviewAccess
	{
		public Guid Id { get; init; }
		public bool CanDecide { get; init; }
	}

	private async Task<RefundReviewAccess?> GetRefundReviewAccessAsync(FeeRefundRequest request) =>
		await AsyncExecuter.FirstOrDefaultAsync((await GetRefundReviewAccessQueryAsync(request.AcademicYearId))
			.Where(access => access.Id == request.Id));

	private async Task FilterAvailableActionsAsync(FeeRefundRequest request, FeeRefundRequestDto dto,
		RefundActionCheckCache? cache = null)
	{
		Task<RefundReviewAccess?>? access = null;
		async Task<bool> AllowedAsync(bool decision)
		{
			if (cache != null)
				return cache.CanDecide.TryGetValue(request.Id, out var canDecide) && (!decision || canDecide);
			var result = await (access ??= GetRefundReviewAccessAsync(request));
			return result != null && (!decision || result.CanDecide);
		}

		async Task<bool> GrantedAsync(string permission)
		{
			if (cache != null && cache.Grants.TryGetValue(permission, out var granted)) return granted;
			var result = await AuthorizationService.IsGrantedAsync(permission);
			if (cache != null) cache.Grants[permission] = result;
			return result;
		}
		var required = new Dictionary<string, string>
		{
			["edit"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Edit,
			["delete"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Delete,
			["submit"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Submit,
			["cancel"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Cancel,
			["startReview"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.StartReview,
			["approve"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Approve,
			["reject"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Reject,
			["recordPayout"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Process,
			["process"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Process,
			["retryProcessing"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.RetryProcessing,
			["reverse"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Reverse,
			["confirmPayout"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.VerifyPayout,
			["failPayout"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.FailPayout,
			["createReplacement"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Add,
			["returnPayout"] = ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Reverse,
		};
		var filtered = new List<string>();
		foreach (var action in dto.AvailableActions)
		{
			if (!required.TryGetValue(action, out var permission) ||
				!await GrantedAsync(permission)) continue;
			if (action == "edit" && (!request.CanEdit ||
				(request.WorkflowVersion == 1 && !IsRefundRequester(request) && !await AllowedAsync(decision: false)))) continue;
			if (action == "approve" && request.WorkflowVersion == 1 &&
				(request.RequestOrigin == FeeRefundRequest.ParentOrigin
					? !dto.AllowedPayoutMethods.Any(method => method != "Cash")
					: request.RefundMethod == "Cash") &&
				!await GrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Process)) continue;
			if ((action is "approve" or "reject" or "startReview") && !await AllowedAsync(decision: true)) continue;
			if ((action == "confirmPayout" || action == "failPayout") &&
				request.Settlements.LastOrDefault()?.InitiatedByUserId == CurrentUser.Id &&
				(action == "failPayout" || request.RefundMethod != "Cash")) continue;
			filtered.Add(action);
		}
		dto.AvailableActions = filtered;
	}

	private async Task EnsureRefundVisibleAsync(FeeRefundRequest request)
	{
		if (request.FinanceExternalSourceLinkId.HasValue)
		{
			await ExternalRefundAccess.RequireAsync(request, ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.View);
			return;
		}
		if (!request.StudentId.HasValue)
		{
			await financeScopeAccessService.EnsureCollectionPayerAccessibleAsync(
				request.StudentId, request.FinanceFeeAccountId);
			return;
		}
		var visible = await GetVisibleRefundRequestIdsAsync(request.AcademicYearId);
		if (!await AsyncExecuter.AnyAsync(visible.Where(id => id == request.Id)))
			throw new Volo.Abp.Authorization.AbpAuthorizationException(
				"Refund request is outside your Finance scope.");
	}

	internal async Task<IQueryable<Guid>> GetVisibleRefundRequestIdsAsync(Guid academicYearId)
	{
		var scopedStudents = await financeScopeAccessService.GetRefundScopedStudentIdsQueryAsync(
			CurrentUser.Id ?? Guid.Empty, academicYearId, ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.View);
		var scopedAccounts = await financeScopeAccessService.GetScopedFeeAccountIdsQueryAsync();
		var requests = await feeRefundRepository.GetQueryableAsync();
		return requests.Where(r => r.TenantId == CurrentTenant.Id && r.AcademicYearId == academicYearId &&
			((r.StudentId.HasValue && scopedStudents.Contains(r.StudentId.Value)) ||
			 (!r.StudentId.HasValue && r.FinanceFeeAccountId.HasValue &&
				scopedAccounts.Contains(r.FinanceFeeAccountId.Value)))).Select(r => r.Id);
	}

    internal async Task<IQueryable<Guid>> GetDashboardVisibleRefundRequestIdsAsync(Guid academicYearId)
    {
        var visible = await GetVisibleRefundRequestIdsAsync(academicYearId);
        var external = await ExternalRefundAccess.GetReadableRequestIdsAsync();
        return (await feeRefundRepository.GetQueryableAsync()).Where(request =>
            request.TenantId == CurrentTenant.Id && request.AcademicYearId == academicYearId &&
            (request.FinanceExternalSourceLinkId.HasValue ? external.Contains(request.Id) : visible.Contains(request.Id)))
            .Select(request => request.Id);
    }

	private async Task<IQueryable<RefundReviewAccess>> GetRefundReviewAccessQueryAsync(Guid? academicYearId)
	{
		var canApprove = await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Approve);
		var canReject = await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Reject);
		var canStart = await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.StartReview);
		var requests = (await feeRefundRepository.GetQueryableAsync()).Where(request =>
			request.TenantId == CurrentTenant.Id && (!academicYearId.HasValue || request.AcademicYearId == academicYearId.Value));
		if (!canApprove && !canReject && !canStart)
			return requests.Where(_ => false).Select(request => new RefundReviewAccess { Id = request.Id });

		var canProcess = canApprove && await AuthorizationService.IsGrantedAsync(
			ShikshaMitraSubmodulePermissions.Finance.Fees_Refund.Process);
		var scope = await financeReviewerAccessService.GetReportingScopeAsync();
		// Use the recorded creator for ordinary version 1 refunds, including rows edited before submitter preservation.
		requests = requests.Where(request => (request.RefundPolicyVersionId.HasValue || request.ConcessionRequestId.HasValue) &&
			request.CreatorId != scope.ActorId &&
			(request.SubmittedByUserId != scope.ActorId ||
			 (request.WorkflowVersion == 1 && request.CreatorId.HasValue && !request.ConcessionRequestId.HasValue &&
			  !request.FinanceExternalSourceLinkId.HasValue)) &&
			(request.Status == FeeRefundStatus.Submitted &&
			 (canReject || (request.WorkflowVersion != 1 && canStart) ||
			  (canApprove && (request.WorkflowVersion != 1 || request.RequestOrigin == FeeRefundRequest.ParentOrigin || request.RefundMethod != "Cash" || canProcess))) ||
			 request.WorkflowVersion != 1 && request.Status == FeeRefundStatus.UnderReview &&
			 (canApprove || canReject)));
		if (!scope.IsAdmin)
		{
			var familyReceipts = await financeReviewerAccessService.GetFamilyReviewReceiptsAsync("refund_create");
			var reporteeIds = scope.ReporteeIds;
			requests = requests.Where(request => request.StudentId.HasValue &&
				(request.CreatorId.HasValue || request.SubmittedByUserId.HasValue) &&
				(Enumerable.Contains(reporteeIds, (request.CreatorId ?? request.SubmittedByUserId)!.Value) ||
				 familyReceipts.Any(entry => entry.EntityId == request.Id && entry.AcademicYearId == request.AcademicYearId &&
					entry.ActorUserId == (request.CreatorId ?? request.SubmittedByUserId))));
		}
		var editedIds = await financeAuditWriter.GetEditedRefundIdsAsync(scope.ActorId);
		return requests.Select(request => new RefundReviewAccess
		{
			Id = request.Id,
			CanDecide = request.SubmittedByUserId != scope.ActorId && !editedIds.Contains(request.Id)
		});
	}

	internal async Task<int> CountReviewableRefundsAsync(Guid academicYearId,
		(DateTime StartUtc, DateTime EndUtc)? period = null)
	{
		var reviewable = (await GetRefundReviewAccessQueryAsync(academicYearId))
			.Where(access => access.CanDecide).Select(access => access.Id);
		var visible = await GetVisibleRefundRequestIdsAsync(academicYearId);
		var external = await ExternalRefundAccess.GetReadableRequestIdsAsync();
		var requests = await feeRefundRepository.GetQueryableAsync();
		var query = requests.Where(request => request.WorkflowVersion == 1 &&
			reviewable.Contains(request.Id) &&
			(request.FinanceExternalSourceLinkId.HasValue ? external.Contains(request.Id) : visible.Contains(request.Id)));
		if (period is { } range)
			query = query.Where(request => request.CreationTime >= range.StartUtc && request.CreationTime < range.EndUtc);
		return await AsyncExecuter.CountAsync(query);
	}

    private static Dictionary<string, object?>? PreserveMaskedPaymentDetails(FeeRefundRequest request,
        string? method, Dictionary<string, object?>? input)
    {
        if (input == null || method != request.RefundMethod) return input;
        var saved = MapRefundPaymentDetailsToDict(request.RefundPaymentDetails);
        if (saved == null) return input;
        var result = new Dictionary<string, object?>(input);
        foreach (var key in new[] { "beneficiaryAccountNumber", "upiId", "chequeNumber", "ddNumber" })
            if (saved.TryGetValue(key, out var original) && original != null &&
                result.TryGetValue(key, out var submitted) && submitted?.ToString() == Mask(original.ToString()!))
                result[key] = original;
        return result;
    }

	private static Dictionary<string, object?>? MaskPaymentDetails(Dictionary<string, object?>? source)
	{
		if (source == null) return null;
		var sensitive = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{ "beneficiaryAccountNumber", "upiId", "chequeNumber", "ddNumber" };
		return source.ToDictionary(x => x.Key, x => sensitive.Contains(x.Key) && x.Value is not null
			? Mask(x.Value.ToString()!) : x.Value);
	}

	private static string Mask(string value) => value.Length <= 4 ? "****" : new string('*', value.Length - 4) + value[^4..];

	private static Dictionary<string, object?>? MapRefundPaymentDetailsToDict(RefundPaymentDetails? details) =>
		details switch
		{
			null => null,
			CashRefundDetails cash => new()
			{
				["refundDate"] = cash.RefundDate == default ? null : cash.RefundDate.ToString("yyyy-MM-dd"),
				["receivedBy"] = cash.ReceivedBy, ["remarks"] = cash.Remarks,
			},
			ChequeRefundDetails cheque => new()
			{
				["refundDate"] = cheque.ChequeIssueDate == default ? null : cheque.ChequeIssueDate.ToString("yyyy-MM-dd"),
				["chequeNumber"] = cheque.ChequeNumber, ["payeeName"] = cheque.PayeeName,
				["sourceBankAccount"] = cheque.SourceBankAccount, ["remarks"] = cheque.Remarks,
			},
			DemandDraftRefundDetails dd => new()
			{
				["issueDate"] = dd.IssueDate == default ? null : dd.IssueDate.ToString("yyyy-MM-dd"),
				["ddNumber"] = dd.DdNumber, ["bankName"] = dd.BankName,
				["branchName"] = dd.BranchName, ["payeeName"] = dd.PayeeName,
				["sourceBankAccount"] = dd.SourceBankAccount, ["remarks"] = dd.Remarks,
			},
			BankTransferRefundDetails bt => new()
			{
				["refundDate"] = bt.TransferDate == default ? null : bt.TransferDate.ToString("yyyy-MM-dd"),
				["transactionId"] = bt.TransactionId, ["sourceBankAccount"] = bt.SourceBankAccount,
				["beneficiaryName"] = bt.BeneficiaryName, ["beneficiaryBankName"] = bt.BeneficiaryBankName,
				["beneficiaryAccountNumber"] = bt.BeneficiaryAccountNumber,
				["ifscCode"] = bt.IfscCode, ["remarks"] = bt.Remarks,
			},
			UpiRefundDetails upi => new()
			{
				["refundDate"] = upi.RefundDate == default ? null : upi.RefundDate.ToString("yyyy-MM-dd"),
				["transactionId"] = upi.TransactionId, ["sourceBankAccount"] = upi.SourceBankAccount,
				["beneficiaryName"] = upi.BeneficiaryName, ["upiId"] = upi.UpiId, ["remarks"] = upi.Remarks,
			},
			_ => null,
		};

	private async Task PopulateRefundDetailsAsync(FeeRefundRequestDto dto, FeeRefundRequest request)
	{
		var dueIds = request.Lines.Where(line => line.DueFeeId.HasValue)
			.Select(line => line.DueFeeId!.Value).Distinct().ToArray();
		Dictionary<Guid, RefundDueDisplayFacts> facts = [];
		if (dueIds.Length > 0)
		{
			var dues = await dueFeeRepository.GetListAsync(due => Enumerable.Contains(dueIds, due.Id) &&
				(request.FinanceFeeAccountId.HasValue ? due.FinanceFeeAccountId == request.FinanceFeeAccountId
					: due.StudentId == request.StudentId &&
					(!request.StudentFeeStructureId.HasValue || due.StudentFeeStructureId == request.StudentFeeStructureId)));
			facts = dues.ToDictionary(due => due.Id,
				due => new RefundDueDisplayFacts(due.OriginalAmount, (int)due.Status));
		}
		RefundRequestDetailProjection.Populate(dto, facts);
	}

}
