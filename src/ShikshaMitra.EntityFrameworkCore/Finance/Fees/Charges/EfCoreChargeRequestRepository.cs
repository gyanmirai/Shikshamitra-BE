using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;

namespace ShikshaMitra.EntityFrameworkCore.Finance.Fees.Charges;

public class EfCoreChargeRequestRepository(
	IDbContextProvider<ShikshaMitraDbContext> dbContextProvider,
	IRepository<Charge, Guid> chargeRepository,
	IRepository<ChargeCategory, Guid> chargeCategoryRepository
	)
	: EfCoreRepository<ShikshaMitraDbContext, ChargeRequest, Guid>(dbContextProvider), IChargeRequestRepository
{
	public async Task<ChargeRequestDetailResult?> GetWithLinesAsync(
		Guid chargeRequestId,
		CancellationToken cancellationToken = default)
	{
		var db = await GetDbContextAsync();

		var header = await (
			from request in db.Set<ChargeRequest>().AsNoTracking()
			join category in db.Set<ChargeCategory>().AsNoTracking() on request.ChargeCategoryId equals category.Id
			join academicYear in db.Set<AcademicYear>().AsNoTracking() on request.AcademicYearId equals academicYear.Id
			join requestor in db.Set<IdentityUser>().AsNoTracking() on request.RequestorId equals requestor.Id
			where request.Id == chargeRequestId && request.SchoolDueDate == null
			select new { request, category, academicYear, requestor }
		).IgnoreAutoIncludes().FirstOrDefaultAsync(cancellationToken);

		if (header is null)
		{
			return null;
		}

		var lines = await (
			from charge in db.Set<Charge>().AsNoTracking()
			join student in db.Set<Student>().AsNoTracking() on charge.StudentId equals (Guid?)student.Id
			join standard in db.Set<Standard>().AsNoTracking() on charge.StandardId equals (Guid?)standard.Id
			join division in db.Set<Division>().AsNoTracking() on charge.DivisionId equals (Guid?)division.Id
			where charge.ChargeRequestId == chargeRequestId && charge.SchoolDueDate == null
			select new ChargeLineJoinResult
			{
				Charge = charge, StudentId = student.Id, FirstName = student.FirstName,
				MiddleName = student.MiddleName, LastName = student.LastName, GrNo = student.GrNo,
				RollNo = student.RollNo, StandardName = standard.Name, DivisionName = division.Name
			}
		).IgnoreAutoIncludes().ToListAsync(cancellationToken);

		return new ChargeRequestDetailResult(
			header.request,
			header.category,
			header.requestor,
			header.academicYear,
			lines);
	}

	public async Task<(List<ChargeRequestJoinResult> Items, int TotalCount, ChargeRequestStatusCounts StatusCounts)> GetChargeRequestsPagedAsync(
		Guid academicYearId,
		int status,
		int page,
		int pageSize,
		Guid? boardId = null,
		Guid? educationMediumId = null,
		Guid? standardId = null,
		Guid? divisionId = null,
		string? search = null,
		string? sortBy = null,
		string? sortOrder = null,
		IReadOnlyCollection<Guid>? scopedStudentIds = null,
		CancellationToken cancellationToken = default,
		IReadOnlyCollection<ChargeColumnFilter>? columnFilters = null,
		ChargeRequestReadScope? readScope = null,
		ChargeRequestListFilter? listFilter = null)
	{
		var chargeQuery = (await GetQueryableAsync()).AsNoTracking().IgnoreAutoIncludes();
		chargeQuery = chargeQuery.Where(r => r.AcademicYearId == academicYearId && r.SchoolDueDate == null);

		chargeQuery = boardId.HasValue
			? chargeQuery.Where(r => r.BoardId == boardId.Value)
			: chargeQuery.Where(r => r.BoardId != Guid.Empty);

		chargeQuery = educationMediumId.HasValue ?
			chargeQuery.Where(r => r.EducationMediumId == educationMediumId.Value) :
			chargeQuery.Where(r => r.EducationMediumId != Guid.Empty);

		var chargeLineQuery = (await chargeRepository.GetQueryableAsync()).AsNoTracking().IgnoreAutoIncludes();
		chargeLineQuery = chargeLineQuery.Where(c => c.AcademicYearId == academicYearId && c.SchoolDueDate == null);
		if (readScope != null)
			chargeQuery = ApplyCompleteLineReadScope(chargeQuery, chargeLineQuery, readScope);
		if (scopedStudentIds is not null)
		{
			if (scopedStudentIds.Count == 0)
				return ([], 0, new ChargeRequestStatusCounts(0, 0));
			chargeLineQuery = chargeLineQuery.Where(c => c.StudentId.HasValue && scopedStudentIds.Contains(c.StudentId.Value));
			chargeQuery = chargeQuery.Where(r => chargeLineQuery.Any(c => c.ChargeRequestId == r.Id));
		}

		if (!string.IsNullOrWhiteSpace(search))
		{
			var term = search.Trim().ToLower();
			chargeQuery = chargeQuery.Where(r =>
				r.ChargeName.ToLower().Contains(term) ||
				r.PurposeDescription.ToLower().Contains(term));
		}

		if (standardId.HasValue || divisionId.HasValue)
		{
			if (standardId.HasValue)
				chargeLineQuery = chargeLineQuery.Where(c => c.StandardId == standardId.Value);
			if (divisionId.HasValue)
				chargeLineQuery = chargeLineQuery.Where(c => c.DivisionId == divisionId.Value);
			chargeQuery = chargeQuery.Where(r => chargeLineQuery.Any(line => line.ChargeRequestId == r.Id));
		}

		columnFilters ??= [];
		chargeQuery = ApplyListFilters(chargeQuery, listFilter, await chargeCategoryRepository.GetQueryableAsync());
		chargeQuery = await ChargeColumnFilterQuery.ApplyAsync(chargeQuery, chargeLineQuery,
			await chargeCategoryRepository.GetQueryableAsync(), columnFilters, cancellationToken);
		var descending = string.Equals(sortOrder, "desc", StringComparison.OrdinalIgnoreCase);
		var progressSort = (sortBy ?? string.Empty).Trim().ToLowerInvariant();
		var ordered = progressSort switch
		{
			"chargename" => descending ? chargeQuery.OrderByDescending(r => r.ChargeName) : chargeQuery.OrderBy(r => r.ChargeName),
			"amount" => descending ? chargeQuery.OrderByDescending(r => r.Amount) : chargeQuery.OrderBy(r => r.Amount),
			"duedate" => descending ? chargeQuery.OrderByDescending(r => r.DueDate) : chargeQuery.OrderBy(r => r.DueDate),
			"priority" => descending ? chargeQuery.OrderByDescending(r => r.Priority) : chargeQuery.OrderBy(r => r.Priority),
			_ => chargeQuery.OrderByDescending(r => r.CreationTime)
		};
		// Class/division and user scope select requests, but their lifecycle uses the entire batch.
		var candidateIds = await ordered.ThenBy(r => r.Id).Select(r => r.Id).ToListAsync(cancellationToken);
		var progress = await GetPaymentProgressAsync(candidateIds, cancellationToken,
			new LineVisibility(academicYearId, standardId, divisionId, scopedStudentIds?.ToHashSet()));
		var countable = progress.Values.Where(value =>
			ChargeColumnFilter.MatchesStatus(columnFilters, value.Payment.WorkflowStatus)).ToList();
		var statusCounts = new ChargeRequestStatusCounts(
			countable.Count(value => value.Payment.WorkflowStatus == ChargeWorkflowStatus.Pending),
			countable.Count(value => value.Payment.WorkflowStatus == ChargeWorkflowStatus.InProcess),
			countable.Count(value => value.Payment.WorkflowStatus == ChargeWorkflowStatus.Completed),
			countable.Count(value => value.Payment.WorkflowStatus == ChargeWorkflowStatus.Rejected));
		var matchingIds = progress.Where(x => (int)x.Value.Payment.WorkflowStatus == status &&
			ChargeColumnFilter.MatchesStatus(columnFilters, x.Value.Payment.WorkflowStatus))
			.Select(x => x.Key).ToHashSet();

		// get total count before applying pagination.
		var totalCount = matchingIds.Count;
		if (totalCount == 0 || (long)(page - 1) * pageSize >= totalCount)
			return ([], totalCount, statusCounts);

		List<Guid> pageIds;
		if (progressSort is "paidstudentcount" or "outstandingstudentcount" or "waivedstudentcount" or "studentcount")
		{
			// Payment progress is calculated from allocations before paging, just like lifecycle status.
			int SortValue(Guid requestId) => progressSort switch
			{
				"paidstudentcount" => progress[requestId].Payment.PaidStudentCount,
				"outstandingstudentcount" => progress[requestId].Payment.OutstandingStudentCount,
				"waivedstudentcount" => progress[requestId].Payment.WaivedStudentCount,
				_ => progress[requestId].StudentCount
			};
			pageIds = (descending ? matchingIds.OrderByDescending(SortValue) : matchingIds.OrderBy(SortValue))
				.ThenBy(id => id).Skip((page - 1) * pageSize).Take(pageSize).ToList();
		}
		else
		{
			pageIds = candidateIds.Where(matchingIds.Contains).Skip((page - 1) * pageSize).Take(pageSize).ToList();
		}
		// Reapply the complete-line visibility predicate when projecting the selected page.
		var selected = await chargeQuery.Where(request => pageIds.Contains(request.Id))
			.ToDictionaryAsync(request => request.Id, cancellationToken);
		var charges = pageIds.Where(selected.ContainsKey).Select(id => selected[id]).ToList();

		var chargeCategoryIds = charges.Select(c => c.ChargeCategoryId).Distinct().ToList();
		var requestorIds = charges.Select(c => c.RequestorId).Distinct().ToList();
		var db = await GetDbContextAsync();
		var chargeCategories = await db.Set<ChargeCategory>().IgnoreAutoIncludes().AsNoTracking()
			.Where(category => chargeCategoryIds.Contains(category.Id)).ToListAsync(cancellationToken);
		var requestors = await db.Set<IdentityUser>().IgnoreAutoIncludes().AsNoTracking()
			.Where(u => requestorIds.Contains(u.Id))
			.Select(user => new { user.Id, Name = user.Name ?? user.UserName ?? string.Empty })
			.ToDictionaryAsync(user => user.Id, user => user.Name, cancellationToken);

		// Join charges with categories and project to result.
		var result = from charge in charges
					 join category in chargeCategories on charge.ChargeCategoryId equals category.Id
					 select new ChargeRequestJoinResult(
						 charge,
						 category,
						 requestors.GetValueOrDefault(charge.RequestorId) ?? string.Empty,
						 progress[charge.Id].StudentCount,
						 progress[charge.Id].PendingCount,
						 progress[charge.Id].StudentCount - progress[charge.Id].PendingCount,
						 progress[charge.Id].Payment.WorkflowStatus,
						 progress[charge.Id].Payment.PaidStudentCount,
						 progress[charge.Id].Payment.OutstandingStudentCount,
						 progress[charge.Id].Payment.WaivedStudentCount,
						 progress[charge.Id].Payment.CanCancel
					 );

		return (result.ToList(), totalCount, statusCounts);
	}

	public async Task<IQueryable<ChargeLineJoinResult>> GetChargeLinesQueryAsync(
		Guid academicYearId,
		int? status = null,
		Guid? boardId = null,
		Guid? educationMediumId = null)
	{
		var db = await GetDbContextAsync();

		return from charge in db.Set<Charge>().IgnoreAutoIncludes().AsNoTracking()
			join student in db.Set<Student>().AsNoTracking() on charge.StudentId equals (Guid?)student.Id
			join standard in db.Set<Standard>().AsNoTracking() on charge.StandardId equals (Guid?)standard.Id
			join division in db.Set<Division>().AsNoTracking() on charge.DivisionId equals (Guid?)division.Id
			where charge.AcademicYearId == academicYearId && charge.SchoolDueDate == null
			where !status.HasValue || charge.Status == (ChargeStatus)status.Value
			where !boardId.HasValue || charge.BoardId == boardId.Value
			where !educationMediumId.HasValue || charge.EducationMediumId == educationMediumId.Value
			select new ChargeLineJoinResult
			{
				Charge = charge, StudentId = student.Id, FirstName = student.FirstName,
				MiddleName = student.MiddleName, LastName = student.LastName, GrNo = student.GrNo,
				RollNo = student.RollNo, StandardName = standard.Name, DivisionName = division.Name
			};
	}

	public async Task<ChargeRequestStatusCounts> GetStatusCountsAsync(
		Guid academicYearId,
		Guid? boardId = null,
		Guid? educationMediumId = null,
		Guid? standardId = null,
		Guid? divisionId = null,
		IReadOnlyCollection<Guid>? scopedStudentIds = null,
		CancellationToken cancellationToken = default,
		string? search = null,
		IReadOnlyCollection<ChargeColumnFilter>? columnFilters = null,
		ChargeRequestReadScope? readScope = null,
		ChargeRequestListFilter? listFilter = null)
	{
		var db = await GetDbContextAsync();

		// Build a base query of charge requests in scope.
		var requestQuery = db.Set<ChargeRequest>().AsNoTracking()
			.Where(r => r.AcademicYearId == academicYearId && r.SchoolDueDate == null);

		if (boardId.HasValue)
			requestQuery = requestQuery.Where(r => r.BoardId == boardId.Value);

		if (educationMediumId.HasValue)
			requestQuery = requestQuery.Where(r => r.EducationMediumId == educationMediumId.Value);

		var chargeLines = db.Set<Charge>().AsNoTracking()
			.Where(c => c.AcademicYearId == academicYearId && c.SchoolDueDate == null);
		if (readScope != null)
			requestQuery = ApplyCompleteLineReadScope(requestQuery, chargeLines, readScope);

		if (scopedStudentIds is not null)
		{
			if (scopedStudentIds.Count == 0)
				return new ChargeRequestStatusCounts(0, 0);
			chargeLines = chargeLines.Where(c => c.StudentId.HasValue && scopedStudentIds.Contains(c.StudentId.Value));
			requestQuery = requestQuery.Where(r => chargeLines.Any(c => c.ChargeRequestId == r.Id));
		}

		if (standardId.HasValue)
			requestQuery = requestQuery.Where(r =>
				chargeLines.Any(c => c.ChargeRequestId == r.Id && c.StandardId == standardId.Value));

		if (divisionId.HasValue)
			requestQuery = requestQuery.Where(r =>
				chargeLines.Any(c => c.ChargeRequestId == r.Id && c.DivisionId == divisionId.Value));

		if (standardId.HasValue) chargeLines = chargeLines.Where(c => c.StandardId == standardId.Value);
		if (divisionId.HasValue) chargeLines = chargeLines.Where(c => c.DivisionId == divisionId.Value);
		if (!string.IsNullOrWhiteSpace(search))
		{
			var term = search.Trim().ToLower();
			requestQuery = requestQuery.Where(r => r.ChargeName.ToLower().Contains(term) || r.PurposeDescription.ToLower().Contains(term));
		}
		columnFilters ??= [];
		requestQuery = ApplyListFilters(requestQuery, listFilter, await chargeCategoryRepository.GetQueryableAsync());
		requestQuery = await ChargeColumnFilterQuery.ApplyAsync(
			requestQuery, chargeLines, db.Set<ChargeCategory>(), columnFilters, cancellationToken);
		// Get all in-scope request IDs.
		var requestIds = await requestQuery.Select(r => r.Id).ToListAsync(cancellationToken);

		if (requestIds.Count == 0)
			return new ChargeRequestStatusCounts(0, 0);

		var progress = await GetPaymentProgressAsync(requestIds, cancellationToken);
		var workflows = progress.Where(x => ChargeColumnFilter.MatchesStatus(columnFilters, x.Value.Payment.WorkflowStatus))
			.ToDictionary(x => x.Key, x => x.Value.Payment.WorkflowStatus);
		return new ChargeRequestStatusCounts(
			workflows.Count(x => x.Value == ChargeWorkflowStatus.Pending),
			workflows.Count(x => x.Value == ChargeWorkflowStatus.InProcess),
			workflows.Count(x => x.Value == ChargeWorkflowStatus.Completed),
			workflows.Count(x => x.Value == ChargeWorkflowStatus.Rejected));
	}

	private static IQueryable<ChargeRequest> ApplyListFilters(
		IQueryable<ChargeRequest> requests, ChargeRequestListFilter? filter, IQueryable<ChargeCategory> categories)
	{
		if (filter?.CategoryId is Guid categoryId)
		{
			var familyVersionIds = categories.FindFamilyVersionIds(categoryId);
			requests = requests.Where(request => familyVersionIds.Contains(request.ChargeCategoryId));
		}
		if (filter?.DueDateFrom is DateTimeOffset from)
			requests = requests.Where(request => request.DueDate >= from);
		if (filter?.DueDateBefore is DateTimeOffset before)
			requests = requests.Where(request => request.DueDate < before);
		return requests;
	}

	private static IQueryable<ChargeRequest> ApplyCompleteLineReadScope(
		IQueryable<ChargeRequest> requests, IQueryable<Charge> allLines,
		ChargeRequestReadScope scope)
	{
		var studentIds = scope.StudentIds.Distinct().ToArray();
		if (scope.ReviewRequestIds is { } reviewRequestIds)
			requests = requests.Where(request => reviewRequestIds.Contains(request.Id));
		return requests.Where(request =>
			allLines.Any(line => line.ChargeRequestId == request.Id) &&
			!allLines.Any(line => line.ChargeRequestId == request.Id &&
				(!line.StudentId.HasValue || !Enumerable.Contains(studentIds, line.StudentId.Value))));
	}

	private sealed record BatchProgress(ChargePaymentProgress Payment, int StudentCount, int PendingCount);
	private sealed record LineVisibility(Guid AcademicYearId, Guid? StandardId, Guid? DivisionId, IReadOnlySet<Guid>? StudentIds);

	private async Task<Dictionary<Guid, BatchProgress>> GetPaymentProgressAsync(
		List<Guid> requestIds, CancellationToken cancellationToken, LineVisibility? visibility = null)
	{
		if (requestIds.Count == 0) return [];
		var db = await GetDbContextAsync();
		var lines = await db.Set<Charge>().AsNoTracking()
			.Where(line => requestIds.Contains(line.ChargeRequestId))
			.Select(line => new { line.Id, line.ChargeRequestId, line.Status, line.Amount,
				line.AcademicYearId, line.SchoolDueDate, line.StudentId, line.StandardId, line.DivisionId })
			.ToListAsync(cancellationToken);
		var hasApprovedLines = lines.Any(line => line.Status == ChargeStatus.Approved);
		// Keep the approved-line selection in SQL so PostgreSQL does not have to plan an
		// allocation query against a potentially thousands-element UUID array.
		var approvedIds = db.Set<Charge>().AsNoTracking()
			.Where(line => requestIds.Contains(line.ChargeRequestId) && line.Status == ChargeStatus.Approved)
			.Select(line => line.Id);
		var allocations = !hasApprovedLines ? [] : await (from allocation in db.Set<ChargeCollectionRecord>().AsNoTracking()
			join transaction in db.Set<FeeRecordMetadata>().AsNoTracking()
				on allocation.FeeRecordMetadataId equals transaction.Id into transactions
			from transaction in transactions.DefaultIfEmpty()
			where approvedIds.Contains(allocation.ChargeId)
			select new { allocation.ChargeId, allocation.Amount,
				Status = transaction == null ? (FeeCollectionStatus?)null : transaction.Status })
			.GroupBy(x => x.ChargeId)
			.Select(group => new
			{
				ChargeId = group.Key,
				Collected = group.Sum(x => x.Status.HasValue && x.Status != FeeCollectionStatus.Reversed ? x.Amount : 0m),
				HasActiveCollection = group.Count(x => x.Status != FeeCollectionStatus.Reversed) > 0
			}).ToListAsync(cancellationToken);
		var collected = allocations.ToDictionary(row => row.ChargeId, row => row.Collected);
		var waived = !hasApprovedLines ? new Dictionary<Guid, decimal>() : await db.Set<ChargeWaiverApplication>().AsNoTracking()
			.Where(x => approvedIds.Contains(x.ChargeId))
			.GroupBy(x => x.ChargeId)
			.Select(group => new { ChargeId = group.Key, Amount = group.Sum(x => x.EffectiveAmount) })
			.ToDictionaryAsync(x => x.ChargeId, x => x.Amount, cancellationToken);
		// Cancellation must also fail closed for allocations with missing transaction evidence,
		// exactly like the command guard. Only an explicitly reversed collection is safe.
		var activeCollectionIds = allocations.Where(x => x.HasActiveCollection).Select(x => x.ChargeId).ToHashSet();
		var linesByRequest = lines.ToLookup(line => line.ChargeRequestId);
		return requestIds.ToDictionary(id => id, id =>
		{
			ChargePaymentLine Map(Guid lineId, ChargeStatus lineStatus, decimal amount) =>
				new(lineStatus, amount, collected.GetValueOrDefault(lineId),
					waived.GetValueOrDefault(lineId), activeCollectionIds.Contains(lineId));
			var batchLines = linesByRequest[id];
			var entireBatch = ChargePaymentProgress.Resolve(batchLines.Select(line => Map(line.Id, line.Status, line.Amount)));
			var visibleLines = (visibility is null ? batchLines : batchLines.Where(line =>
				line.AcademicYearId == visibility.AcademicYearId && line.SchoolDueDate == null &&
				(!visibility.StandardId.HasValue || line.StandardId == visibility.StandardId) &&
				(!visibility.DivisionId.HasValue || line.DivisionId == visibility.DivisionId) &&
				(visibility.StudentIds is null || (line.StudentId.HasValue && visibility.StudentIds.Contains(line.StudentId.Value))))).ToList();
			var visible = visibleLines.Count == batchLines.Count() ? entireBatch : ChargePaymentProgress.Resolve(visibleLines
				.Select(line => Map(line.Id, line.Status, line.Amount)));
			return new BatchProgress(visible with { CanCancel = entireBatch.CanCancel, WorkflowStatus = entireBatch.WorkflowStatus },
				visibleLines.Count, visibleLines.Count(line => line.Status == ChargeStatus.Pending));
		});
	}
}
