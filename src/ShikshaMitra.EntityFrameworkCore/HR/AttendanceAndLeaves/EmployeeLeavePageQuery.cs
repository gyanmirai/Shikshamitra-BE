using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal static class EmployeeLeavePageQuery
{
	public static async Task<(int TotalCount, List<Guid> PageIds)> GetManagementListPageAsync(
		DbContext dbContext,
		IQueryable<EmployeeLeave> dbSet,
		DateTime rangeStart,
		DateTime rangeEnd,
		LeaveManagementListFilters filters,
		string? search,
		int skip,
		int take,
		Guid? employeeId,
		IReadOnlyCollection<Guid>? employeeIds,
		IReadOnlyCollection<Guid>? markedEmployeeIds,
		CancellationToken cancellationToken)
	{
		var rs = rangeStart.Date;
		var re = rangeEnd.Date;
		dbSet = ApplyReadScope(dbSet, employeeId, employeeIds, markedEmployeeIds);

		if (IsSqlite(dbContext))
		{
			return await EmployeeLeaveSqlitePageQuery.GetManagementListPageAsync(
				dbSet, rs, re, filters, search, skip, take, cancellationToken);
		}

		var filterStart = new DateTimeOffset(DateTime.SpecifyKind(rs, DateTimeKind.Utc));
		var filterEndExclusive = new DateTimeOffset(DateTime.SpecifyKind(re.AddDays(1), DateTimeKind.Utc));
		var query = dbSet.Where(x => x.StartDate >= filterStart && x.StartDate < filterEndExclusive);

		query = ApplySharedFilters(dbContext, query, filters, search);
		return await PageAsync(query, skip, take, cancellationToken);
	}

	public static async Task<(int TotalCount, List<Guid> PageIds)> GetCalendarPageAsync(
		DbContext dbContext,
		IQueryable<EmployeeLeave> dbSet,
		DateOnly rangeStart,
		DateOnly rangeEnd,
		LeaveManagementListFilters filters,
		string? search,
		int skip,
		int take,
		Guid? employeeId,
		IReadOnlyCollection<Guid>? employeeIds,
		IReadOnlyCollection<Guid>? markedEmployeeIds,
		CancellationToken cancellationToken)
	{
		var query = ApplyReadScope(dbSet, employeeId, employeeIds, markedEmployeeIds)
			.Where(x => x.StartDateOnly <= rangeEnd && x.EndDateOnly >= rangeStart);
		if (filters.MediumStageId is Guid stageId)
		{
			var matchingUsers = LeaveCalendarStageQuery.UsersInStage(dbContext, filters.AcademicYearId, stageId);
			query = query.Where(leave => leave.Employee != null && leave.Employee.UserId.HasValue &&
				matchingUsers.Contains(leave.Employee.UserId.Value));
		}
		query = ApplySharedFilters(dbContext, query, filters, search);
		return await PageAsync(query, skip, take, cancellationToken);
	}

	private static IQueryable<EmployeeLeave> ApplySharedFilters(
		DbContext dbContext,
		IQueryable<EmployeeLeave> query,
		LeaveManagementListFilters filters,
		string? search)
	{
		query = query.Where(x => x.LeavePolicy != null && x.LeavePolicy.AcademicYearId == filters.AcademicYearId);
		query = ApplyOptionalFilters(query, filters);

		return ApplySearchFilter(dbContext, query, search);
	}

	internal static IQueryable<EmployeeLeave> ApplyReadScope(
		IQueryable<EmployeeLeave> query,
		Guid? employeeId,
		IReadOnlyCollection<Guid>? legacyEmployeeIds,
		IReadOnlyCollection<Guid>? markedEmployeeIds)
	{
		if (employeeId is Guid target)
			query = query.Where(leave => leave.EmployeeId == target);

		if (legacyEmployeeIds is null && markedEmployeeIds is null)
			return query;

		var legacy = legacyEmployeeIds?.ToArray() ?? [];
		var marked = markedEmployeeIds?.ToArray() ?? [];
		var allLegacy = legacyEmployeeIds is null;
		var allMarked = markedEmployeeIds is null;
		var visible = query.Select(LeaveReadTarget.Projection)
			.Where(leave => leave.IsMarked ? allMarked || Enumerable.Contains(marked, leave.EmployeeId)
				: allLegacy || Enumerable.Contains(legacy, leave.EmployeeId))
			.Select(leave => leave.Id);
		return query.Where(leave => visible.Contains(leave.Id));
	}

	private static IQueryable<EmployeeLeave> ApplyOptionalFilters(
		IQueryable<EmployeeLeave> query,
		LeaveManagementListFilters filters)
	{
		if (filters.Status.HasValue)
		{
			query = query.Where(x => x.Status == filters.Status.Value);
		}

		if (filters.LeavePolicyId.HasValue)
		{
			query = query.Where(x => x.LeavePolicyId == filters.LeavePolicyId.Value);
		}

		if (filters.PaidType.HasValue)
		{
			query = query.Where(x => x.PaidType == filters.PaidType.Value);
		}

		if (filters.CreditPending)
		{
			query = query.Where(x => x.PendingCreditUnits > 0m);
		}

		return query;
	}

	private static IQueryable<EmployeeLeave> ApplySearchFilter(
		DbContext dbContext,
		IQueryable<EmployeeLeave> query,
		string? search)
	{
		if (string.IsNullOrWhiteSpace(search))
		{
			return query;
		}

		var s = search.Trim();
		var matchingEmployeeIds = dbContext.Set<Employee>()
			.Where(e =>
				e.EmployeeCode.Contains(s) ||
				((e.FirstName ?? "") + " " + (e.LastName ?? "")).Contains(s) ||
				((e.FirstName ?? "") + " " + (e.MiddleName ?? "") + " " + (e.LastName ?? "")).Contains(s) ||
				(e.FirstName != null && e.FirstName.Contains(s)) ||
				(e.LastName != null && e.LastName.Contains(s)) ||
				(e.MiddleName != null && e.MiddleName.Contains(s)))
			.Select(e => e.Id);

		return query.Where(x =>
			(x.Description != null && x.Description.Contains(s)) ||
			matchingEmployeeIds.Contains(x.EmployeeId));
	}

	private static async Task<(int TotalCount, List<Guid> PageIds)> PageAsync(
		IQueryable<EmployeeLeave> query,
		int skip,
		int take,
		CancellationToken cancellationToken)
	{
		var totalCount = await query.CountAsync(cancellationToken);
		var pageIds = await query
			.OrderByDescending(x => x.CreationTime).ThenBy(x => x.Id)
			.Skip(skip)
			.Take(take)
			.Select(x => x.Id)
			.ToListAsync(cancellationToken);

		return (totalCount, pageIds);
	}

	private static bool IsSqlite(DbContext dbContext) =>
		dbContext.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
}
