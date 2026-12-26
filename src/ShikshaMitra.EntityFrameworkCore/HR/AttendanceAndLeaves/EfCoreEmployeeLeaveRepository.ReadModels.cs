using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class EfCoreEmployeeLeaveRepository
{
	public async Task<List<PayrollApprovedLeaveRow>> GetApprovedPayrollLeaveRowsAsync(
		IReadOnlyCollection<Guid> employeeIds,
		DateTimeOffset rangeStart,
		DateTimeOffset rangeEnd,
		CancellationToken cancellationToken = default)
	{
		if (employeeIds.Count == 0)
		{
			return new List<PayrollApprovedLeaveRow>();
		}

		var dbContext = await GetDbContextAsync();
		var dbSet = await GetDbSetAsync();
		var employeeIdList = employeeIds.ToList();
		var query = dbSet
			.IgnoreAutoIncludes()
			.AsNoTracking()
			.Where(x =>
				employeeIdList.Contains(x.EmployeeId) &&
				x.Status == EmployeeLeaveStatusType.Approved);

		if (dbContext.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true)
		{
			var sqliteRows = await ProjectPayrollLeaveRows(query).ToListAsync(cancellationToken);
			return sqliteRows
				.Where(x => x.StartDate <= rangeEnd && x.EndDate >= rangeStart)
				.ToList();
		}

		return await ProjectPayrollLeaveRows(query
				.Where(x => x.StartDate <= rangeEnd && x.EndDate >= rangeStart))
			.ToListAsync(cancellationToken);
	}

	public async Task<List<ApprovedAttendanceLeaveRow>> GetApprovedAttendanceLeaveRowsForDateAsync(
		IReadOnlyCollection<Guid> employeeIds,
		DateOnly attendanceDate,
		CancellationToken cancellationToken = default)
	{
		if (employeeIds.Count == 0)
		{
			return new List<ApprovedAttendanceLeaveRow>();
		}

		var dbSet = await GetDbSetAsync();
		var employeeIdList = employeeIds.ToList();
		return await dbSet
			.IgnoreAutoIncludes()
			.AsNoTracking()
			.Where(x =>
				employeeIdList.Contains(x.EmployeeId) &&
				x.Status == EmployeeLeaveStatusType.Approved &&
				x.StartDateOnly <= attendanceDate &&
				x.EndDateOnly >= attendanceDate)
			.Select(x => new ApprovedAttendanceLeaveRow(
				x.Id,
				x.EmployeeId,
				x.HalfDay,
				x.StartDate,
				x.EndDate,
				x.ShiftHalf.HasValue || x.ApprovedLeaveStart.HasValue || x.ApprovedLeaveEnd.HasValue ||
				x.ApprovedExpectedWorkStart.HasValue || x.ApprovedExpectedWorkEnd.HasValue ||
				x.ApprovedSchoolTimeZoneId != null || x.ApprovedShiftAssignmentId.HasValue,
				x.ApprovedSchoolTimeZoneId, x.ApprovedLeaveStart, x.ApprovedLeaveEnd,
				x.ApprovedExpectedWorkStart, x.ApprovedExpectedWorkEnd, x.ShiftHalf))
			.ToListAsync(cancellationToken);
	}

	public async Task<LeaveReadTarget?> FindReadTargetAsync(Guid id, CancellationToken cancellationToken = default) =>
		await (await GetDbSetAsync()).Where(leave => leave.Id == id)
			.Select(LeaveReadTarget.Projection).FirstOrDefaultAsync(cancellationToken);

	public async Task<IQueryable<EmployeeLeave>> GetStaffReadQueryAsync(
		IReadOnlyCollection<Guid>? employeeIds,
		IReadOnlyCollection<Guid>? markedEmployeeIds) =>
		EmployeeLeavePageQuery.ApplyReadScope(
			(await GetDbSetAsync()).IgnoreAutoIncludes().AsNoTracking(), employeeId: null, employeeIds, markedEmployeeIds);

	public async Task<(int TotalCount, List<Guid> PageIds)> GetPagedIdsForManagementListAsync(
		DateTime rangeStart,
		DateTime rangeEnd,
		LeaveManagementListFilters filters,
		string? search,
		int skip,
		int take,
		Guid? employeeId = null,
		IReadOnlyCollection<Guid>? employeeIds = null,
		IReadOnlyCollection<Guid>? markedEmployeeIds = null,
		CancellationToken cancellationToken = default)
	{
		return await EmployeeLeavePageQuery.GetManagementListPageAsync(
			await GetDbContextAsync(),
			await GetDbSetAsync(),
			rangeStart,
			rangeEnd,
			filters,
			search,
			skip,
			take,
			employeeId,
			employeeIds,
			markedEmployeeIds,
			cancellationToken);
	}

	public async Task<(int TotalCount, List<Guid> PageIds)> GetPagedIdsForCalendarAsync(
		DateOnly rangeStart,
		DateOnly rangeEnd,
		LeaveManagementListFilters filters,
		string? search,
		int skip,
		int take,
		Guid? employeeId = null,
		IReadOnlyCollection<Guid>? employeeIds = null,
		IReadOnlyCollection<Guid>? markedEmployeeIds = null,
		CancellationToken cancellationToken = default)
	{
		return await EmployeeLeavePageQuery.GetCalendarPageAsync(
			await GetDbContextAsync(),
			await GetDbSetAsync(),
			rangeStart,
			rangeEnd,
			filters,
			search,
			skip,
			take,
			employeeId,
			employeeIds,
			markedEmployeeIds,
			cancellationToken);
	}

	private static IQueryable<PayrollApprovedLeaveRow> ProjectPayrollLeaveRows(IQueryable<EmployeeLeave> query)
	{
		return query.Select(x => new PayrollApprovedLeaveRow(
			x.EmployeeId,
			x.StartDate,
			x.EndDate,
			x.HalfDay,
			x.ApprovedPaidType,
			x.LeavePolicyRule != null ? x.LeavePolicyRule.PaidType : LeavePaidType.Unpaid,
			x.LeavePolicyRule != null ? x.LeavePolicyRule.PayrollCategory : "UNPAID"));
	}
}
