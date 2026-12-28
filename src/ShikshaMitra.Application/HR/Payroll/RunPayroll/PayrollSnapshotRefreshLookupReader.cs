using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollSnapshotRefreshLookupReader(
	IRepository<EmployeeAttendance, Guid> attendanceRepository,
	IRepository<PayrollRunReview, Guid> payrollRunReviewRepository,
	StaffHolidayReader staffHolidays,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	public async Task<Dictionary<Guid, List<EmployeeAttendance>>> GetAttendanceRecordsAsync(
		List<Guid> employeeIds,
		DateOnly startDate,
		DateOnly endDate)
	{
		using var tracking = attendanceRepository.DisableTracking();
		var attendanceQuery = await attendanceRepository.GetQueryableAsync();

		var attendanceRecords = await asyncExecuter.ToListAsync(
			attendanceQuery
				.Where(a =>
					employeeIds.Contains(a.EmployeeId) &&
					a.AttendanceDate >= startDate &&
					a.AttendanceDate <= endDate)
		);

		await staffHolidays.MarkEndedHolidayWorkAsync(attendanceRecords);
		return attendanceRecords
			.GroupBy(a => a.EmployeeId)
			.ToDictionary(g => g.Key, g => g.ToList());
	}

	public async Task<Dictionary<Guid, PayrollRunReview>> GetReviewsByEmployeeAsync(string monthYear, List<Guid> employeeIds)
	{
		using var tracking = payrollRunReviewRepository.DisableTracking();
		var query = await payrollRunReviewRepository.GetQueryableAsync();

		return (await asyncExecuter.ToListAsync(query.Where(x =>
			x.MonthYear == monthYear && employeeIds.Contains(x.EmployeeId))))
			.GroupBy(x => x.EmployeeId)
			.ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.ReviewedAt).First());
	}
}
