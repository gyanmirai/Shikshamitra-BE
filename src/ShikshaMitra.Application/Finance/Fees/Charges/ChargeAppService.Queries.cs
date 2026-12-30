using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Data;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.Charges.Dtos;
using ShikshaMitra.Students;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.Finance.Fees.Charges;

public partial class ChargeAppService
{
	public async Task<ChargeListResponse> GetAllAsync(GetChargesRequest input)
	{
		if (!Enum.IsDefined(typeof(ChargeWorkflowStatus), input.Status))
			throw new Volo.Abp.Validation.AbpValidationException("Invalid charge workflow status.");

		if (input.AcademicYearId == Guid.Empty)
			throw new Volo.Abp.Validation.AbpValidationException("academicYearId is required.");

		if (input.DueDateFrom >= input.DueDateBefore)
			throw new Volo.Abp.Validation.AbpValidationException("The due date range must end after it starts.");

		var page = Math.Max(1, input.Page);
		var pageSize = Math.Clamp(input.PageSize, 1, MaxPageSize);
		var scopedStudentIds = await AsyncExecuter.ToListAsync(await GetChargeReadScopeAsync(input.AcademicYearId));
		var columnFilters = ChargeColumnFilter.Parse(input.Filters);
		var listFilter = new ChargeRequestListFilter(input.ChargeCategoryId,
			input.DueDateFrom?.ToUniversalTime(), input.DueDateBefore?.ToUniversalTime());
		var readScope = new ChargeRequestReadScope(scopedStudentIds,
			input.AwaitingMyReview
				? await GetReviewableChargeIdsAsync(input.AcademicYearId, input.StandardId, input.DivisionId)
				: null);
		var (items, totalCount, statusCounts) = await chargeRequestRepository.GetChargeRequestsPagedAsync(
			input.AcademicYearId, input.Status, page, pageSize,
			input.BoardId, input.EducationMediumId, input.StandardId, input.DivisionId, input.Search,
			input.SortBy, input.SortOrder, scopedStudentIds, columnFilters: columnFilters,
			readScope: readScope, listFilter: listFilter);
		if (!input.BoardId.HasValue || !input.EducationMediumId.HasValue)
			statusCounts = await chargeRequestRepository.GetStatusCountsAsync(
				input.AcademicYearId, input.BoardId, input.EducationMediumId,
				input.StandardId, input.DivisionId, scopedStudentIds, search: input.Search,
				columnFilters: columnFilters, readScope: readScope, listFilter: listFilter);
		var actionPermissions = new Dictionary<string, bool>();
		if (items.Any(item => item.PendingCount == item.StudentCount))
		{
			actionPermissions[ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Update] =
				await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Update);
			actionPermissions[ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Delete] =
				await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Delete);
		}
		var reviewRows = items.Where(item => item.PendingCount > 0 &&
			CurrentUser.Id != item.Request.RequestorId).ToList();
		if (reviewRows.Count > 0)
		{
			actionPermissions[ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Approve] =
				await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Approve);
			actionPermissions[ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Reject] =
				await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Reject);
		}
		if (items.Any(item => item.CanCancel))
			actionPermissions[ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Void] =
				await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Void);
		var mappedItems = new System.Collections.Generic.List<ChargeListItem>();
		foreach (var item in items)
		{
			var dto = MapToListItem(item);
			dto.AvailableActions = await GetAvailableActionsAsync(
				item.Request.RequestorId,
				item.PendingCount > 0, item.PendingCount == item.StudentCount,
				item.CanCancel, actionPermissions);
			mappedItems.Add(dto);
		}

		return new ChargeListResponse
		{
			Success = true, Items = mappedItems,
			TotalCount = totalCount, CurrentPage = page, PageSize = pageSize,
			TotalPages = (int)Math.Ceiling(totalCount / (double)pageSize),
			PendingCount = statusCounts.Pending, ProcessedCount = statusCounts.Processed,
			InProcessCount = statusCounts.Processed, CompletedCount = statusCounts.Completed, RejectedCount = statusCounts.Rejected,
			Message = "Charges retrieved successfully"
		};
	}

	public async Task<List<ChargeCategoryOption>> GetCategoryOptionsAsync(Guid academicYearId)
	{
		if (academicYearId == Guid.Empty)
			throw new Volo.Abp.Validation.AbpValidationException("academicYearId is required.");

		if (!await financeScopeAccessService.IsAcademicContextAccessibleAsync(academicYearId, null, null, null, null))
			return [];

		var categories = await chargeCategoryRepository.GetQueryableAsync();
		return await AsyncExecuter.ToListAsync(categories
			.Where(category => category.AcademicYearId == academicYearId && !category.SupersededAt.HasValue)
			.OrderBy(category => category.Name)
			.Select(category => new ChargeCategoryOption(category.Id, category.Name)));
	}

	private async Task<IQueryable<Guid>> GetReviewableChargeIdsAsync(
		Guid academicYearId, Guid? standardId = null, Guid? divisionId = null)
	{
		var requests = (await chargeRequestRepository.GetQueryableAsync()).Where(request =>
			request.TenantId == CurrentTenant.Id && request.AcademicYearId == academicYearId);
		if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Approve) &&
			!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.Reject))
			return requests.Where(_ => false).Select(request => request.Id);

		var scope = await financeReviewerAccessService.GetReportingScopeAsync();
		var lines = (await chargeRepository.GetQueryableAsync()).Where(line =>
			line.TenantId == CurrentTenant.Id && line.AcademicYearId == academicYearId &&
			line.SchoolDueDate == null && line.Status == ChargeStatus.Pending);
		if (standardId.HasValue)
			lines = lines.Where(line => line.StandardId == standardId.Value);
		if (divisionId.HasValue)
			lines = lines.Where(line => line.DivisionId == divisionId.Value);
		requests = requests.Where(request => request.RequestorId != scope.ActorId &&
			lines.Any(line => line.ChargeRequestId == request.Id));
		if (!scope.IsAdmin)
		{
			var reporteeIds = scope.ReporteeIds;
			requests = requests.Where(request => Enumerable.Contains(reporteeIds, request.RequestorId));
		}
		return requests.Select(request => request.Id);
	}

	internal async Task<int> CountReviewableChargesAsync(Guid academicYearId,
		(DateTime StartUtc, DateTime EndUtc)? period = null)
	{
		var reviewable = await GetReviewableChargeIdsAsync(academicYearId);
		var students = await GetChargeReadScopeAsync(academicYearId);
		var lines = (await chargeRepository.GetQueryableAsync()).Where(line =>
			line.TenantId == CurrentTenant.Id && line.AcademicYearId == academicYearId && line.SchoolDueDate == null);
		var requests = (await chargeRequestRepository.GetQueryableAsync()).Where(request =>
			reviewable.Contains(request.Id) && request.SchoolDueDate == null &&
			request.BoardId != Guid.Empty && request.EducationMediumId != Guid.Empty &&
			lines.Any(line => line.ChargeRequestId == request.Id) &&
			!lines.Any(line => line.ChargeRequestId == request.Id &&
				(!line.StudentId.HasValue || !students.Contains(line.StudentId.Value))));
		if (period is { } range)
			requests = requests.Where(request => request.CreationTime >= range.StartUtc && request.CreationTime < range.EndUtc);
		return await AsyncExecuter.CountAsync(requests);
	}

	public async Task<ChargeLineListResponse> GetLinesAsync(Guid academicYearId, GetChargeLinesRequest input)
	{
		await EnsureAcademicYearExistsAsync(academicYearId);
		var scopedStudentIds = await GetChargeReadScopeAsync(academicYearId);

		var pageSize = Math.Min(input.PageSize, MaxPageSize);
		var query = (await chargeRequestRepository.GetChargeLinesQueryAsync(
			academicYearId, input.Status, input.BoardId, input.EducationMediumId))
			.Where(row => scopedStudentIds.Contains(row.Student.Id));

		var totalCount = await AsyncExecuter.CountAsync(query);
		var lines = await AsyncExecuter.ToListAsync(
			query.OrderByDescending(x => x.Charge.AppliedOn)
				.Skip((input.Page - 1) * pageSize).Take(pageSize));

		var categoryIds = lines.Select(l => l.Charge.ChargeCategoryId).Distinct().ToList();
		var categories = categoryIds.Count > 0
			? await chargeCategoryRepository.GetListAsync(c => categoryIds.Contains(c.Id)) : [];
		var categoryMap = categories.ToDictionary(c => c.Id);
		var collectedAmounts = await GetCollectedAmountsAsync(lines.Select(line => line.Charge.Id));
		var waivedAmounts = await GetWaivedAmountsAsync(lines.Select(line => line.Charge.Id));

		return new ChargeLineListResponse
		{
			Success = true,
			Items = lines.Select(line =>
			{
				categoryMap.TryGetValue(line.Charge.ChargeCategoryId, out var category);
				var item = MapToLineListItem(line, category);
				item.CollectedAmount = collectedAmounts.GetValueOrDefault(line.Charge.Id);
				item.WaivedAmount = waivedAmounts.GetValueOrDefault(line.Charge.Id);
				item.OutstandingAmount = line.Charge.Status == ChargeStatus.Approved
					? Math.Max(0m, line.Charge.Amount - item.CollectedAmount - item.WaivedAmount) : 0m;
				item.WorkflowStatus = ChargeWorkflowStatusResolver.Resolve([new ChargeWorkflowLine(line.Charge.Status, item.OutstandingAmount)]);
				return item;
			}).ToList(),
			TotalCount = totalCount,
			Message = "Charge lines retrieved successfully"
		};
	}

	public async Task<ChargeDetailResponse> GetByIdAsync(Guid chargeId)
	{
		var detail = await GetChargeRequestDetailsOrThrowAsync(chargeId);
		await EnsureRequestAccessibleAsync(chargeId);
		var audience = ChargeAudienceMapper.DeserializeSnapshot(detail.Request.AudienceSnapshot);

		Volo.Abp.Identity.IdentityUser? lastActor = null;
		var lastLine = detail.Lines.Select(l => l.Charge)
			.Where(c => c.ApprovedBy.HasValue)
			.OrderByDescending(c => c.ApprovedOn)
			.FirstOrDefault();
		if (lastLine?.ApprovedBy is Guid actorId)
			lastActor = await userRepository.FindAsync(actorId);

		var allPending = detail.Lines.Count == 0 || detail.Lines.All(x => x.Charge.Status == ChargeStatus.Pending);
		var hasPending = detail.Lines.Any(x => x.Charge.Status == ChargeStatus.Pending);
		var collectedAmounts = await GetCollectedAmountsAsync(detail.Lines.Select(line => line.Charge.Id));
		var waivedAmounts = await GetWaivedAmountsAsync(detail.Lines.Select(line => line.Charge.Id));
		var studentLines = detail.Lines.Select(line =>
		{
			var item = MapToStudentLine(line);
			item.CollectedAmount = collectedAmounts.GetValueOrDefault(line.Charge.Id);
			item.WaivedAmount = waivedAmounts.GetValueOrDefault(line.Charge.Id);
			item.OutstandingAmount = line.Charge.Status == ChargeStatus.Approved
				? Math.Max(0m, line.Charge.Amount - item.CollectedAmount - item.WaivedAmount) : 0m;
			item.WorkflowStatus = ChargeWorkflowStatusResolver.Resolve([new ChargeWorkflowLine(line.Charge.Status, item.OutstandingAmount)]);
			return item;
		}).ToList();
		var workflowStatus = ChargeWorkflowStatusResolver.Resolve(studentLines.Select(line =>
			new ChargeWorkflowLine((ChargeStatus)line.Status, line.OutstandingAmount)));
		var canCancel = await CanCancelAsync(detail.Lines.Select(line => line.Charge).ToList());
		var availableActions = await GetAvailableActionsAsync(
			detail.Request.RequestorId, hasPending, allPending, canCancel);

		return new ChargeDetailResponse
		{
			Success = true,
			Data = new ChargeDetailData
			{
				ChargeId = detail.Request.Id, ChargeName = detail.Request.ChargeName,
				ChargeCategoryId = detail.Request.ChargeCategoryId, CategoryName = detail.Category.StudentChargeDisplayName,
				PurposeDescription = detail.Request.PurposeDescription, Amount = detail.Request.Amount,
				DueDate = detail.Request.DueDate!.Value, AppliedOn = detail.Request.AppliedOn,
				Priority = (int)detail.Request.Priority,
				Status = (int)DeriveRequestStatus(detail.Lines.Select(l => l.Charge.Status).ToList()),
				AdditionalNotes = detail.Request.AdditionalNotes, Audience = audience,
				AppliedCount = detail.Lines.Count(l => l.Charge.Status == ChargeStatus.Approved),
				IsApprovalRequired = detail.Request.GetProperty<bool>("IsApprovalRequiredAtCreation", true),
				WorkflowStatus = workflowStatus,
				Students = studentLines,
				Requestor = new RequestorInfo
				{
					RequestorId = detail.Requestor.Id,
					RequestorName = detail.Requestor.Name ?? detail.Requestor.UserName ?? string.Empty,
					RequestorRole = "User", RequestedOn = detail.Request.AppliedOn
				},
				ApprovalDetails = new ApprovalDetails
				{
					ApprovedBy = lastLine?.ApprovedBy, ApprovedByName = lastActor?.Name ?? lastActor?.UserName,
					ApprovedOn = lastLine?.ApprovedOn, ApprovalNotes = lastLine?.ApprovalNotes
				},
				AcademicYearId = detail.Request.AcademicYearId,
				AcademicYearName = detail.AcademicYear.Name,
				ConcurrencyStamp = detail.Request.ConcurrencyStamp,
				AvailableActions = availableActions
			},
			Message = "Charge details retrieved successfully"
		};
	}
}
