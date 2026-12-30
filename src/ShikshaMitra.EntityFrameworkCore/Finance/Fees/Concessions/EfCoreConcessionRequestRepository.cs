using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Students;
using ShikshaMitra.Finance.Common;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.Finance.Fees.ConcessionRequests;

public partial class EfCoreConcessionRequestRepository(IDbContextProvider<ShikshaMitraDbContext> dbContextProvider)
	: EfCoreRepository<ShikshaMitraDbContext, ConcessionRequest, Guid>(dbContextProvider),
		IConcessionRequestRepository
{
	public async Task<ConcessionRequest> GetWithDetailsAsync(Guid id, CancellationToken cancellationToken = default)
	{
		var queryable = await GetQueryableAsync();
		var entity = await queryable.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
		if (entity == null)
		{
			throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(ConcessionRequest), id);
		}

		return entity;
	}

	public async Task<List<ConcessionRequest>> GetStudentHistoryPageAsync(Guid studentId,
		IQueryable<Guid> visibleRequestIds, int skip, int take, CancellationToken cancellationToken = default)
	{
		return await (await GetQueryableAsync())
			.Where(request => request.StudentId == studentId && visibleRequestIds.Contains(request.Id))
			.OrderByDescending(request => request.CreationTime).ThenBy(request => request.Id)
			.Skip(skip).Take(take)
			.AsSplitQuery().AsNoTracking()
			.ToListAsync(cancellationToken);
	}

	public async Task<bool> HasPendingForStudentAndTypeAsync(
		Guid studentId,
		Guid concessionTypeId,
		Guid academicYearId,
		Guid? excludeRequestId = null,
		CancellationToken cancellationToken = default)
	{
		var queryable = await GetQueryableAsync();
		return await queryable.AnyAsync(
			x => x.StudentId == studentId
				&& x.ConcessionTypeId == concessionTypeId
				&& x.AcademicYearId == academicYearId
				&& x.Status == ConcessionRequestStatus.Pending
				&& (excludeRequestId == null || x.Id != excludeRequestId.Value),
			cancellationToken);
	}

	public async Task<List<ConcessionApplicationReadRow>> GetListForApplicationsAsync(
		Guid academicYearId,
		Guid boardId,
		Guid educationMediumId,
		ConcessionRequestStatus? status,
		Guid? standardId,
		Guid? divisionId,
		int skip,
		int take,
		IQueryable<Guid>? scopedStudentIdsQuery = null,
		Guid? draftCreatorId = null,
		CancellationToken cancellationToken = default,
        FinanceTableQuery? tableQuery = null, string? tab = null, bool includeReviewableDrafts = false,
		IQueryable<ConcessionRequest>? visibleRequestsQuery = null)
	{
		var query = await BuildApplicationsQueryAsync(
			academicYearId, boardId, educationMediumId, status, standardId, divisionId,
			scopedStudentIdsQuery, draftCreatorId, cancellationToken, tableQuery, tab, includeReviewableDrafts,
			visibleRequestsQuery);

		var ordered = tableQuery is null ? query.OrderByDescending(x => x.CreationTime).ThenBy(x => x.Id) :
			ConcessionApplicationsTableQuery.Order(query, await GetDbContextAsync(), tableQuery);
		// Resolve the authorized, ordered page first. Including child aggregates in the
		// same query can force PostgreSQL to repeatedly evaluate the scoped worklist.
		var pageIds = await ordered.Skip(skip).Take(take).Select(request => request.Id)
			.ToArrayAsync(cancellationToken);
		if (pageIds.Length == 0) return [];

		// Placement or review eligibility may change after paging. Keep the scoped worklist
		// in SQL and project child collections from a keyed root even when it contains a UNION ALL.
		var visiblePageIds = query.Where(request => Enumerable.Contains(pageIds, request.Id))
			.Select(request => request.Id);
		var pageQuery = (await GetQueryableAsync()).IgnoreAutoIncludes().AsNoTracking()
			.Where(request => visiblePageIds.Contains(request.Id));
		var rows = await ProjectApplicationRows(pageQuery).ToListAsync(cancellationToken);
		var rowsById = rows.ToDictionary(row => row.Id);
		return pageIds.Where(rowsById.ContainsKey).Select(id => rowsById[id]).ToList();
	}

	internal static IQueryable<ConcessionApplicationReadRow> ProjectApplicationRows(IQueryable<ConcessionRequest> page) =>
		page.Select(request => new ConcessionApplicationReadRow
		{
			Id = request.Id,
			StudentId = request.StudentId,
			ConcessionTypeId = request.ConcessionTypeId,
			ConcessionPolicyVersionId = request.ConcessionPolicyVersionId,
			StandardId = request.StandardId,
			DivisionId = request.DivisionId,
			CreatorId = request.CreatorId,
			ConcessionTypeDisplayName = request.ConcessionTypeDisplayName,
			ConcessionTypeNameSnapshot = request.ConcessionTypeNameSnapshot,
			TypeRequirementsSnapshotJson = request.TypeRequirementsSnapshotJson,
			ConcurrencyStamp = request.ConcurrencyStamp,
			Status = request.Status,
			CreationTime = request.CreationTime,
			RequestedConcessionAmount = request.ConcessionFeeHeadMappings.Sum(x => x.FeeHeadConcessionAmount),
			ApprovedConcessionAmount = request.ConcessionDueFeeAllocations.Sum(x => x.ConcessionAmount),
			SubmittedDocuments = request.ConcessionRequestDocuments.Where(x => x.Status == 1)
				.Select(x => new ConcessionApplicationDocument(x.DocumentId, x.Url)).ToList(),
		});

	public async Task<int> CountForApplicationsAsync(
		Guid academicYearId,
		Guid boardId,
		Guid educationMediumId,
		ConcessionRequestStatus? status,
		Guid? standardId,
		Guid? divisionId,
		IQueryable<Guid>? scopedStudentIdsQuery = null,
		Guid? draftCreatorId = null,
		CancellationToken cancellationToken = default,
        FinanceTableQuery? tableQuery = null, string? tab = null, bool includeReviewableDrafts = false,
		IQueryable<ConcessionRequest>? visibleRequestsQuery = null)
	{
		var query = await BuildApplicationsQueryAsync(
			academicYearId, boardId, educationMediumId, status, standardId, divisionId,
			scopedStudentIdsQuery, draftCreatorId, cancellationToken, tableQuery, tab, includeReviewableDrafts,
			visibleRequestsQuery);
		return await query.CountAsync(cancellationToken);
	}

	public async Task<Dictionary<ConcessionRequestStatus, int>> GetStatusCountsAsync(
		Guid academicYearId,
		Guid boardId,
		Guid educationMediumId,
		Guid? standardId,
		Guid? divisionId,
		IQueryable<Guid>? scopedStudentIdsQuery = null,
		Guid? draftCreatorId = null,
		CancellationToken cancellationToken = default,
        FinanceTableQuery? tableQuery = null, bool includeReviewableDrafts = false,
		IQueryable<ConcessionRequest>? visibleRequestsQuery = null)
	{
		var query = await BuildApplicationsQueryAsync(
			academicYearId, boardId, educationMediumId, status: null, standardId, divisionId,
			scopedStudentIdsQuery, draftCreatorId, cancellationToken, tableQuery,
			includeReviewableDrafts: includeReviewableDrafts, visibleRequestsQuery: visibleRequestsQuery);

		return await query
			.GroupBy(x => x.Status)
			.Select(g => new { Status = g.Key, Count = g.Count() })
			.ToDictionaryAsync(x => x.Status, x => x.Count, cancellationToken);
	}

	private async Task<IQueryable<ConcessionRequest>> BuildApplicationsQueryAsync(
		Guid academicYearId,
		Guid boardId,
		Guid educationMediumId,
		ConcessionRequestStatus? status,
		Guid? standardId,
		Guid? divisionId,
		IQueryable<Guid>? scopedStudentIdsQuery,
		Guid? draftCreatorId,
		CancellationToken cancellationToken,
        FinanceTableQuery? tableQuery = null, string? tab = null, bool includeReviewableDrafts = false,
		IQueryable<ConcessionRequest>? visibleRequestsQuery = null)
	{
		// Counts, filters and projected rows do not need the request's auto-included collections.
		var queryable = (visibleRequestsQuery ?? await GetQueryableAsync()).IgnoreAutoIncludes().AsNoTracking();
		var query = queryable.Where(c => c.AcademicYearId == academicYearId &&
			c.BoardId == boardId && c.EducationMediumId == educationMediumId);
		if (standardId.HasValue) query = query.Where(c => c.StandardId == standardId.Value);
		if (divisionId.HasValue) query = query.Where(c => c.DivisionId == divisionId.Value);

		// User scope — restrict to students within the caller's access scope
		if (scopedStudentIdsQuery != null)
			query = query.Where(c => scopedStudentIdsQuery.Contains(c.StudentId));
		if (!includeReviewableDrafts)
			query = draftCreatorId.HasValue
				? query.Where(c => c.Status != ConcessionRequestStatus.Draft || c.CreatorId == draftCreatorId.Value)
				: query.Where(c => c.Status != ConcessionRequestStatus.Draft);

		if (status.HasValue)
		{
			query = query.Where(c => c.Status == status.Value);
		}

        var statuses = ConcessionApplicationsTable.Statuses(tab);
        if (statuses.Length > 0) query = query.Where(c => Enumerable.Contains(statuses, c.Status));
        if (tableQuery is not null)
            query = ConcessionApplicationsTableQuery.Filter(query, await GetDbContextAsync(), tableQuery);
		return query;
	}
}
