using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Dashboard;

public class HRDashboardSecondaryReader(
	IEmployeeLeaveRepository leaveRepository,
	IRepository<Employee, Guid> employeeRepository,
	IRepository<PayrollRunItemSnapshot, Guid> payrollRepository,
	IAsyncQueryableExecuter executer,
	ICurrentUser currentUser) : ITransientDependency
{
	internal async Task<int> CountPendingLeavesAsync(List<Guid> scopedIds, UserScopeContext scope)
	{
		if (!HrUserScopeAccess.CanReadAllLeaveRequests(scope))
		{
			var employeeQuery = await employeeRepository.GetQueryableAsync();
			var links = await executer.ToListAsync(employeeQuery.Select(x => new { x.Id, x.UserId, x.ReportingManagerId }));
			var actor = links.FirstOrDefault(x => x.UserId == currentUser.Id)
				?? throw new BusinessException(HRErrorCodes.LeaveEmployeeNotFound);
			var allowed = new HashSet<Guid> { actor.Id };
			var children = links.Where(x => x.ReportingManagerId.HasValue).ToLookup(x => x.ReportingManagerId!.Value, x => x.Id);
			var queue = new Queue<Guid>();
			queue.Enqueue(actor.Id);
			while (queue.TryDequeue(out var manager))
				foreach (var child in children[manager])
					if (allowed.Add(child)) queue.Enqueue(child);
			scopedIds = scopedIds.Where(allowed.Contains).ToList();
		}
		var query = await leaveRepository.GetQueryableAsync();
		return await executer.CountAsync(query.Where(x => scopedIds.Contains(x.EmployeeId) && x.Status == EmployeeLeaveStatusType.Pending));
	}

	internal async Task<HRDashboardPayrollCycleDto> ReadPayrollAsync(string month, List<Guid> employeeIds)
	{
		if (employeeIds.Count == 0) return new() { Month = month };
		var query = await payrollRepository.GetQueryableAsync();
		var summary = await executer.FirstOrDefaultAsync(query
			.Where(x => x.MonthYear == month && employeeIds.Contains(x.EmployeeId))
			.GroupBy(x => x.MonthYear)
			.Select(rows => new
			{
				Total = rows.Count(),
				Reviewed = rows.Count(x => !x.IsLocked && x.ReviewStatus == "REVIEWED"),
				Locked = rows.Count(x => x.IsLocked),
				Updated = rows.Max(x => x.LastModificationTime ?? x.CreationTime)
			}));
		if (summary == null) return new() { Month = month };
		return new HRDashboardPayrollCycleDto
		{
			Month = month, SavedStaffCount = summary.Total,
			ReviewedCount = summary.Reviewed,
			LockedCount = summary.Locked,
			PendingCount = summary.Total - summary.Locked - summary.Reviewed,
			LastUpdatedAt = new DateTimeOffset(summary.Updated)
		};
	}
}
