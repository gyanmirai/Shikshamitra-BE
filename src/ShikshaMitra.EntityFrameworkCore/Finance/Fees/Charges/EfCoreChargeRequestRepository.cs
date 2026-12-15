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
			select new ChargeLineJoinResult { Charge = charge, Student = student, Standard = standard, Division = division }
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
		var chargeQuery = await GetQueryableAsync();
		chargeQuery = chargeQuery.Where(r => r.AcademicYearId == academicYearId && r.SchoolDueDate == null);

		chargeQuery = boardId.HasValue
			? chargeQuery.Where(r => r.BoardId == boardId.Value)
			: chargeQuery.Where(r => r.BoardId != Guid.Empty);

		chargeQuery = educationMediumId.HasValue ?
			chargeQuery.Where(r => r.EducationMediumId == educationMediumId.Value) :
			chargeQuery.Where(r => r.EducationMediumId != Guid.Empty);

		var chargeLineQuery = await chargeRepository.GetQueryableAsync();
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
			var requestIds = await chargeLineQuery.Select(c => c.ChargeRequestId).Distinct().ToListAsync(cancellationToken);
			chargeQuery = chargeQuery.Where(r => requestIds.Contains(r.Id));
		}

		columnFilters ??= [];
		chargeQuery = ApplyListFilters(chargeQuery, listFilter, await chargeCategoryRepository.GetQueryableAsync());
		chargeQuery = await ChargeColumnFilterQuery.ApplyAsync(chargeQuery, chargeLineQuery,
			await chargeCategoryRepository.GetQueryableAsync(), columnFilters, cancellationToken);
		// Class/division and user scope select requests, but their lifecycle uses the entire batch.
		var candidateIds = await chargeQuery.Select(r => r.Id).ToListAsync(cancellationToken);
		var progress = await GetPaymentProgressAsync(candidateIds, cancellationToken, chargeLineQuery);
		var countable = progress.Values.Where(value =>
			ChargeColumnFilter.MatchesStatus(columnFilters, value.WorkflowStatus)).ToList();
		var statusCounts = new ChargeRequestStatusCounts(
			countable.Count(value => value.WorkflowStatus == ChargeWorkflowStatus.Pending),
			countable.Count(value => value.WorkflowStatus == ChargeWorkflowStatus.InProcess),
			countable.Count(value => value.WorkflowStatus == ChargeWorkflowStatus.Completed),
			countable.Count(value => value.WorkflowStatus == ChargeWorkflowStatus.Rejected));
		var matchingIds = progress.Where(x => (int)x.Value.WorkflowStatus == status && ChargeColumnFilter.MatchesStatus(columnFilters, x.Value.WorkflowStatus))
			.Select(x => x.Key).ToList();
		chargeQuery = chargeQuery.Where(r => matchingIds.Contains(r.Id));

		// get total count before applying pagination.
		var totalCount = await chargeQuery.CountAsync(cancellationToken);

		// get actual data with pagination using abp code structure
		var descending = string.Equals(sortOrder, "desc", StringComparison.OrdinalIgnoreCase);
		var ordered = (sortBy ?? string.Empty).Trim().ToLowerInvariant() switch
		{
			"chargename" => descending ? chargeQuery.OrderByDescending(r => r.ChargeName) : chargeQuery.OrderBy(r => r.ChargeName),
			"amount" => descending ? chargeQuery.OrderByDescending(r => r.Amount) : chargeQuery.OrderBy(r => r.Amount),
			"duedate" => descending ? chargeQuery.OrderByDescending(r => r.DueDate) : chargeQuery.OrderBy(r => r.DueDate),
			"priority" => descending ? chargeQuery.OrderByDescending(r => r.Priority) : chargeQuery.OrderBy(r => r.Priority),
			_ => chargeQuery.OrderByDescending(r => r.CreationTime)
		};
		var progressSort = (sortBy ?? string.Empty).Trim().ToLowerInvariant();
		List<ChargeRequest> charges;
		if (progressSort is "paidstudentcount" or "outstandingstudentcount" or "waivedstudentcount" or "studentcount")
		{
			// Payment progress is calculated from allocations before paging, just like lifecycle status.
			var candidates = await chargeQuery.ToListAsync(cancellationToken);
			var studentCounts = await chargeLineQuery.GroupBy(line => line.ChargeRequestId)
				.Select(group => new { Id = group.Key, Count = group.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, cancellationToken);
			int SortValue(ChargeRequest request) => progressSort switch
			{
				"paidstudentcount" => progress[request.Id].PaidStudentCount,
				"outstandingstudentcount" => progress[request.Id].OutstandingStudentCount,
				"waivedstudentcount" => progress[request.Id].WaivedStudentCount,
				_ => studentCounts.GetValueOrDefault(request.Id)
			};
			charges = (descending ? candidates.OrderByDescending(SortValue) : candidates.OrderBy(SortValue))
				.ThenBy(request => request.Id).Skip((page - 1) * pageSize).Take(pageSize).ToList();
		}
		else
		{
			charges = await ordered.ThenBy(r => r.Id).Skip((page - 1) * pageSize)
				.Take(pageSize).ToListAsync(cancellationToken);
		}

		var pageRequestIds = charges.Select(charge => charge.Id).ToList();
		var chargeLines = pageRequestIds.Count == 0 ? [] : await chargeLineQuery
			.Where(line => pageRequestIds.Contains(line.ChargeRequestId))
			.OrderByDescending(line => line.CreationTime).ToListAsync(cancellationToken);

		var chargeCategoryIds = charges.Select(c => c.ChargeCategoryId).Distinct().ToList();
		var chargeCategories = await chargeCategoryRepository.GetListAsync(c => chargeCategoryIds.Contains(c.Id));

		// fetch requestor and academic year details if needed (not included in current result projection to avoid complexity, can be added if required)
		var requestorIds = charges.Select(c => c.RequestorId).Distinct().ToList();
		var academicYearIds = charges.Select(c => c.AcademicYearId).Distinct().ToList();

		var db = await GetDbContextAsync();
		var requestors = await db.Set<IdentityUser>().IgnoreAutoIncludes().AsNoTracking()
			.Where(u => requestorIds.Contains(u.Id))
			.ToDictionaryAsync(u => u.Id, cancellationToken);

		var academicYears = await db.Set<AcademicYear>().IgnoreAutoIncludes().AsNoTracking()
			.Where(a => academicYearIds.Contains(a.Id))
			.ToDictionaryAsync(a => a.Id, cancellationToken);

		// Join charges with categories and project to result.
		var result = from charge in charges
					 join category in chargeCategories on charge.ChargeCategoryId equals category.Id
					 let requestor = requestors.ContainsKey(charge.RequestorId) ? requestors[charge.RequestorId] : null
					 let academicYear = academicYears.ContainsKey(charge.AcademicYearId) ? academicYears[charge.AcademicYearId] : null
					 select new ChargeRequestJoinResult(
						 charge,
						 category,
						 requestor!,
						 academicYear!,
						 chargeLines.Count(cl => cl.ChargeRequestId == charge.Id),
						 chargeLines.Count(cl => cl.ChargeRequestId == charge.Id && cl.Status == ChargeStatus.Pending),
						 chargeLines.Count(cl => cl.ChargeRequestId == charge.Id && cl.Status != ChargeStatus.Pending),
						 progress[charge.Id].WorkflowStatus,
						 progress[charge.Id].PaidStudentCount,
						 progress[charge.Id].OutstandingStudentCount,
						 progress[charge.Id].WaivedStudentCount,
						 progress[charge.Id].CanCancel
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
			select new ChargeLineJoinResult { Charge = charge, Student = student, Standard = standard, Division = division };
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
		var workflows = progress.Where(x => ChargeColumnFilter.MatchesStatus(columnFilters, x.Value.WorkflowStatus))
			.ToDictionary(x => x.Key, x => x.Value.WorkflowStatus);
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

	private async Task<Dictionary<Guid, ChargePaymentProgress>> GetPaymentProgressAsync(
		List<Guid> requestIds, CancellationToken cancellationToken, IQueryable<Charge>? visibleLineQuery = null)
	{
		if (requestIds.Count == 0) return [];
		var db = await GetDbContextAsync();
		var lines = await db.Set<Charge>().AsNoTracking()
			.Where(line => requestIds.Contains(line.ChargeRequestId))
			.Select(line => new { line.Id, line.ChargeRequestId, line.Status, line.Amount })
			.ToListAsync(cancellationToken);
		var chargeIds = lines.Select(line => line.Id).ToList();
		var allocations = await (from allocation in db.Set<ChargeCollectionRecord>().AsNoTracking()
			join transaction in db.Set<FeeRecordMetadata>().AsNoTracking()
				on allocation.FeeRecordMetadataId equals transaction.Id into transactions
			from transaction in transactions.DefaultIfEmpty()
			where chargeIds.Contains(allocation.ChargeId)
			select new { allocation.ChargeId, allocation.Amount,
				Status = transaction == null ? (FeeCollectionStatus?)null : transaction.Status })
			.ToListAsync(cancellationToken);
		var collected = allocations.Where(x => x.Status.HasValue && x.Status != FeeCollectionStatus.Reversed)
			.GroupBy(x => x.ChargeId)
			.ToDictionary(g => g.Key, g => g.Sum(x => Convert.ToDecimal(x.Amount)));
		var waived = await db.Set<ChargeWaiverApplication>().AsNoTracking()
			.Where(x => chargeIds.Contains(x.ChargeId))
			.GroupBy(x => x.ChargeId)
			.Select(group => new { ChargeId = group.Key, Amount = group.Sum(x => x.EffectiveAmount) })
			.ToDictionaryAsync(x => x.ChargeId, x => x.Amount, cancellationToken);
		// Cancellation must also fail closed for allocations with missing transaction evidence,
		// exactly like the command guard. Only an explicitly reversed collection is safe.
		var activeCollectionIds = allocations.Where(x => x.Status != FeeCollectionStatus.Reversed)
			.Select(x => x.ChargeId).ToHashSet();
		var visibleIds = visibleLineQuery is null ? null :
			(await visibleLineQuery.Where(line => requestIds.Contains(line.ChargeRequestId))
				.Select(line => line.Id).ToListAsync(cancellationToken)).ToHashSet();
		var linesByRequest = lines.ToLookup(line => line.ChargeRequestId);
		return requestIds.ToDictionary(id => id, id =>
		{
			ChargePaymentLine Map(Guid lineId, ChargeStatus lineStatus, decimal amount) =>
				new(lineStatus, amount, collected.GetValueOrDefault(lineId),
					waived.GetValueOrDefault(lineId), activeCollectionIds.Contains(lineId));
			var entireBatch = ChargePaymentProgress.Resolve(linesByRequest[id]
				.Select(line => Map(line.Id, line.Status, line.Amount)));
			if (visibleIds is null) return entireBatch;
			// Counts obey the same row scope and class/division filters as StudentCount.
			var visible = ChargePaymentProgress.Resolve(linesByRequest[id].Where(line => visibleIds.Contains(line.Id))
				.Select(line => Map(line.Id, line.Status, line.Amount)));
			return visible with { CanCancel = entireBatch.CanCancel, WorkflowStatus = entireBatch.WorkflowStatus };
		});
	}
}
