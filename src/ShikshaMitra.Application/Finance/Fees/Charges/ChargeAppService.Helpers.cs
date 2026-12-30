using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Charges.Dtos;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;

namespace ShikshaMitra.Finance.Fees.Charges;

public partial class ChargeAppService
{
	private async Task<ChargeAudienceDto> ResolveAudienceDtoAsync(CreateChargeRequest input)
	{
		if (input.Audience is not null)
			return input.Audience;

		if (!input.StudentId.HasValue)
			throw new BusinessException(FinanceChargeErrorCodes.EmptyChargeAudience);

		var student = await studentRepository.FindAsync(input.StudentId.Value)
			?? throw new BusinessException(FinanceChargeErrorCodes.StudentNotFound)
				.WithData("StudentId", input.StudentId.Value);

		return ChargeAudienceMapper.BuildLegacyAudience(student, input.StudentId.Value);
	}

	private async Task<ChargeResponse> BuildChargeResponseAsync(ChargeRequest request, int studentCount, string message)
	{
		var category = await chargeCategoryRepository.GetAsync(request.ChargeCategoryId);
		var requestor = await userRepository.GetAsync(request.RequestorId);
		var academicYear = await academicYearRepository.GetAsync(request.AcademicYearId);
		var lines = await chargeRepository.GetListAsync(c => c.ChargeRequestId == request.Id);
		var status = DeriveRequestStatus(lines.Select(l => l.Status).ToList());
		var workflowStatus = await GetWorkflowStatusAsync(lines);

		return new ChargeResponse
		{
			Success = true,
			Data = new ChargeData
			{
				ChargeId = request.Id, ChargeName = request.ChargeName,
				ResolvedStudentCount = studentCount,
				ChargeCategoryId = request.ChargeCategoryId, CategoryName = category.StudentChargeDisplayName,
				PurposeDescription = request.PurposeDescription, Amount = request.Amount,
				DueDate = request.DueDate!.Value, AppliedOn = request.AppliedOn,
				Priority = (int)request.Priority, Status = (int)status, WorkflowStatus = workflowStatus,
				BoardId = request.BoardId!.Value, EducationMediumId = request.EducationMediumId!.Value,
				AdditionalNotes = request.AdditionalNotes,
				RequestorId = request.RequestorId,
				RequestorName = requestor.Name ?? requestor.UserName ?? string.Empty,
				RequestedOn = request.AppliedOn,
				AcademicYearId = request.AcademicYearId, AcademicYearName = academicYear.Name,
				ConcurrencyStamp = request.ConcurrencyStamp,
				AvailableActions = await GetAvailableActionsAsync(
					request.RequestorId,
					lines.Any(l => l.Status == ChargeStatus.Pending),
					lines.Count == 0 || lines.All(l => l.Status == ChargeStatus.Pending),
					await CanCancelAsync(lines))
			},
			Message = message
		};
	}

	private static ChargeListItem MapToListItem(ChargeRequestJoinResult r) =>
		new()
		{
			ChargeId = r.Request.Id, ChargeName = r.Request.ChargeName,
			BoardId = r.Request.BoardId!.Value, EducationMediumId = r.Request.EducationMediumId!.Value,
			ChargeCategoryId = r.Category.Id, CategoryName = r.Category.StudentChargeDisplayName,
			Amount = r.Request.Amount, PurposeDescription = r.Request.PurposeDescription,
			DueDate = r.Request.DueDate!.Value, AppliedOn = r.Request.AppliedOn,
			Priority = (int)r.Request.Priority,
			DisplayStatus = (int)r.WorkflowStatus, WorkflowStatus = r.WorkflowStatus,
			StudentCount = r.StudentCount, ProcessedCount = r.ProcessedCount,
			PaidStudentCount = r.PaidStudentCount, OutstandingStudentCount = r.OutstandingStudentCount,
			WaivedStudentCount = r.WaivedStudentCount,
			RequestorId = r.Request.RequestorId,
			RequestorName = r.RequestorName,
			RequestedOn = r.Request.AppliedOn, AdditionalNotes = r.Request.AdditionalNotes
			,ConcurrencyStamp = r.Request.ConcurrencyStamp
		};

	private static ChargeLineListItem MapToLineListItem(ChargeLineJoinResult line, ChargeCategory? category)
	{
		return new ChargeLineListItem
		{
			ChargeId = line.Charge.ChargeRequestId, ChargeLineId = line.Charge.Id,
			ChargeName = line.Charge.ChargeName, StudentId = line.StudentId,
			StudentName = $"{line.FirstName} {line.MiddleName} {line.LastName}".Trim(),
			GrNumber = line.GrNo?.ToString() ?? string.Empty,
			RollNumber = line.RollNo?.ToString() ?? string.Empty,
			StandardName = line.StandardName, DivisionName = line.DivisionName,
			ChargeCategoryId = line.Charge.ChargeCategoryId, CategoryName = category?.StudentChargeDisplayName ?? string.Empty,
			Amount = line.Charge.Amount, PurposeDescription = line.Charge.PurposeDescription,
			DueDate = line.Charge.DueDate!.Value, Status = (int)line.Charge.Status,
			CollectedAmount = 0m, OutstandingAmount = line.Charge.Status == ChargeStatus.Approved ? line.Charge.Amount : 0m
		};
	}

	private static ChargeStudentLineDto MapToStudentLine(ChargeLineJoinResult line)
	{
		return new ChargeStudentLineDto
		{
			ChargeLineId = line.Charge.Id,
			StudentId = line.StudentId,
			StudentName = $"{line.FirstName} {line.MiddleName} {line.LastName}".Trim(),
			GrNumber = line.GrNo?.ToString() ?? string.Empty,
			RollNumber = line.RollNo,
			StandardName = line.StandardName, DivisionName = line.DivisionName,
			Status = (int)line.Charge.Status,
			CollectedAmount = 0m,
			OutstandingAmount = line.Charge.Status == ChargeStatus.Approved ? line.Charge.Amount : 0m
		};
	}

	private static ChargeStatus DeriveRequestStatus(IReadOnlyList<ChargeStatus> lineStatuses)
	{
		if (lineStatuses.Count == 0 || lineStatuses.Any(s => s == ChargeStatus.Pending))
			return ChargeStatus.Pending;
		if (lineStatuses.All(s => s == ChargeStatus.Rejected)) return ChargeStatus.Rejected;
		if (lineStatuses.All(s => s == ChargeStatus.Voided)) return ChargeStatus.Voided;
		return ChargeStatus.Approved;
	}

	private async Task<ChargeRequest> GetChargeRequestOrThrowAsync(Guid chargeRequestId)
	{
		var request = await chargeRequestRepository.FindAsync(chargeRequestId)
			?? throw new BusinessException(FinanceChargeErrorCodes.ChargeRequestNotFound).WithData("ChargeId", chargeRequestId);
		EnsureLegacyRequest(request);
		return request;
	}

	private static void EnsureLegacyRequest(ChargeRequest request)
	{
		if (request.SchoolDueDate.HasValue || !request.DueDate.HasValue || !request.BoardId.HasValue || !request.EducationMediumId.HasValue)
			throw new BusinessException(ShikshaMitra.Library.LibraryFinanceErrorCodes.SourceAlreadyLinked,
				"Use the source receivable workflow for this external assessment.");
	}

	private async Task<ChargeRequestDetailResult> GetChargeRequestDetailsOrThrowAsync(Guid chargeRequestId) =>
		await chargeRequestRepository.GetWithLinesAsync(chargeRequestId)
			?? throw new BusinessException(FinanceChargeErrorCodes.ChargeRequestNotFound)
				.WithData("ChargeId", chargeRequestId);

	private async Task EnsureAcademicYearExistsAsync(Guid academicYearId)
	{
		var years = await academicYearRepository.GetQueryableAsync();
		if (!await AsyncExecuter.AnyAsync(years.Where(year => year.Id == academicYearId)))
			throw new BusinessException(FinanceChargeErrorCodes.AcademicYearNotFound)
				.WithData("AcademicYearId", academicYearId);
	}

	private async Task EnsureAllLinesPendingOrThrowAsync(Guid chargeRequestId, bool forDelete)
	{
		var lines = await chargeRepository.GetQueryableAsync();
		if (await AsyncExecuter.AnyAsync(lines.Where(line =>
			line.ChargeRequestId == chargeRequestId && line.Status != ChargeStatus.Pending)))
			throw new BusinessException(FinanceChargeErrorCodes.ChargeRequestNotFullyPending);
	}

	private static void EnsureConcurrencyStamp(ChargeRequest request, string? concurrencyStamp)
	{
		if (string.IsNullOrWhiteSpace(concurrencyStamp))
			throw new BusinessException(FinanceChargeErrorCodes.ConcurrencyStampRequired);
		if (!string.Equals(request.ConcurrencyStamp, concurrencyStamp, StringComparison.Ordinal))
			throw new BusinessException(FinanceChargeErrorCodes.ConcurrencyConflict);
	}

	private Task<IQueryable<Guid>> GetChargeReadScopeAsync(Guid academicYearId) =>
		financeScopeAccessService.GetRequestScopedStudentIdsQueryAsync(
			academicYearId, ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.View);

	private async Task EnsureLinesAccessibleAsync(IEnumerable<Guid> studentIds)
	{
		var ids = studentIds.Distinct().ToList();
		var scopedQuery = await financeScopeAccessService.GetScopedStudentIdsQueryAsync();
		var accessibleCount = await AsyncExecuter.CountAsync(scopedQuery.Where(id => ids.Contains(id)));
		if (accessibleCount != ids.Count)
			throw new Volo.Abp.Authorization.AbpAuthorizationException(
				"Access denied: one or more charge lines are outside your user scope.");
	}

	private async Task EnsureRequestAccessibleAsync(Guid chargeRequestId)
	{
		var request = await chargeRequestRepository.GetAsync(chargeRequestId);
		EnsureLegacyRequest(request);
		var lines = (await chargeRepository.GetQueryableAsync()).Where(line => line.ChargeRequestId == chargeRequestId);
		var studentIds = await AsyncExecuter.ToListAsync(lines.Select(line => line.StudentId).Distinct());
		if (studentIds.Count == 0 || studentIds.Any(id => !id.HasValue))
			throw new Volo.Abp.Authorization.AbpAuthorizationException(
				"Access denied: charge request has no accessible student lines.");
		var scopedStudents = await GetChargeReadScopeAsync(request.AcademicYearId);
		var ids = studentIds.Select(id => id!.Value).ToArray();
		var count = await AsyncExecuter.CountAsync(scopedStudents.Where(id => Enumerable.Contains(ids, id)));
		if (count != ids.Length)
			throw new Volo.Abp.Authorization.AbpAuthorizationException(
				"Access denied: one or more charge lines are outside your user scope.");
	}

	private async Task<List<string>> GetAvailableActionsAsync(
		Guid requestorId,
		bool hasPending, bool allPending, bool canCancel,
		IReadOnlyDictionary<string, bool>? permissionGrants = null)
	{
		Task<bool> IsGrantedAsync(string permission) => permissionGrants is not null &&
			permissionGrants.TryGetValue(permission, out var granted)
				? Task.FromResult(granted) : AuthorizationService.IsGrantedAsync(permission);
		var actions = new List<string> { "View" };
		if (allPending && await IsGrantedAsync(
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Update))
			actions.Add("Edit");
		if (allPending && await IsGrantedAsync(
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Delete))
			actions.Add("Delete");
		if (hasPending && CurrentUser.Id != requestorId)
		{
			var canApprove = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Approve);
			var canReject = await IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Reject);
			if ((canApprove || canReject) && await financeReviewerAccessService.IsReportingReviewerAsync(requestorId))
			{
				if (canApprove) actions.Add("Approve");
				if (canReject) actions.Add("Reject");
			}
		}
		if (canCancel && await IsGrantedAsync(
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Void))
			actions.Add("Void");
		return actions;
	}

	private async Task<bool> CanCancelAsync(IReadOnlyList<Charge> lines)
	{
		var approvedIds = lines.Where(line => line.Status == ChargeStatus.Approved).Select(line => line.Id).ToList();
		if (approvedIds.Count == 0) return false;
		var allocations = await chargeCollectionRecordRepository.GetQueryableAsync();
		var transactions = await feeRecordMetadataRepository.GetQueryableAsync();
		return !await AsyncExecuter.AnyAsync(allocations.Where(allocation =>
			approvedIds.Contains(allocation.ChargeId) && !transactions.Any(transaction =>
				transaction.Id == allocation.FeeRecordMetadataId &&
				transaction.Status == ShikshaMitra.Finance.Fees.Collections.FeeCollectionStatus.Reversed)));
	}

	private async Task<ChargeWorkflowStatus> GetWorkflowStatusAsync(IReadOnlyList<Charge> lines)
	{
		// A pending decision or a batch without approved lines has no payment-dependent status.
		if (lines.Count == 0 || lines.Any(line => line.Status == ChargeStatus.Pending))
			return ChargeWorkflowStatus.Pending;
		var approvedIds = lines.Where(line => line.Status == ChargeStatus.Approved).Select(line => line.Id).ToList();
		if (approvedIds.Count == 0)
			return ChargeWorkflowStatus.Rejected;
		var collected = await GetCollectedAmountsAsync(approvedIds);
		var waived = await GetWaivedAmountsAsync(approvedIds);
		return ChargeWorkflowStatusResolver.Resolve(lines.Select(line => new ChargeWorkflowLine(
			line.Status, Math.Max(0m, line.Amount - collected.GetValueOrDefault(line.Id) - waived.GetValueOrDefault(line.Id)))));
	}

	private async Task<Dictionary<Guid, decimal>> GetWaivedAmountsAsync(IEnumerable<Guid> chargeLineIds)
	{
		var ids = chargeLineIds.Distinct().ToList();
		if (ids.Count == 0) return [];
		var waivers = await chargeWaiverRepository.GetQueryableAsync();
		var totals = await AsyncExecuter.ToListAsync(waivers.Where(x => ids.Contains(x.ChargeId))
			.GroupBy(x => x.ChargeId).Select(group => new { ChargeId = group.Key, Amount = group.Sum(x => x.EffectiveAmount) }));
		return totals.ToDictionary(row => row.ChargeId, row => row.Amount);
	}

	private async Task<Dictionary<Guid, decimal>> GetCollectedAmountsAsync(IEnumerable<Guid> chargeLineIds)
	{
		var ids = chargeLineIds.Distinct().ToList();
		if (ids.Count == 0) return [];
		var allocations = await chargeCollectionRecordRepository.GetQueryableAsync();
		var transactions = await feeRecordMetadataRepository.GetQueryableAsync();
		var totals = await AsyncExecuter.ToListAsync(
			from allocation in allocations
			join transaction in transactions on allocation.FeeRecordMetadataId equals transaction.Id
			where ids.Contains(allocation.ChargeId) &&
				transaction.Status != ShikshaMitra.Finance.Fees.Collections.FeeCollectionStatus.Reversed
			group allocation by allocation.ChargeId into rows
			select new { ChargeId = rows.Key, Amount = rows.Sum(row => row.Amount) });
		return totals.ToDictionary(row => row.ChargeId, row => row.Amount);
	}
}
