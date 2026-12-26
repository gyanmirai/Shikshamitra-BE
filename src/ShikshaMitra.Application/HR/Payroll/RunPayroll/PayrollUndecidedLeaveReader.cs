using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>
/// Reads leave still waiting for a decision when payroll is about to lock. It stays outside the payroll calculation
/// so a staff request cannot make a reviewed or submitted payroll out of date.
/// </summary>
public class PayrollUndecidedLeaveReader(IEmployeeLeaveRepository leaves, IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<List<PayrollUndecidedLeaveDto>> ReadAsync(string payrollMonth, IQueryable<PayrollPreviewEmployee> staff)
	{
		var (year, month, _) = PayrollRunRules.ParseMonth(payrollMonth);
		var firstDay = new DateOnly(year, month, 1);
		var lastDay = PayrollRunRules.GetPayrollMonthEndDate(year, month);
		return await queries.ToListAsync(
			from leave in await leaves.GetQueryableAsync()
			join person in staff on leave.EmployeeId equals person.EmployeeId
			where (leave.Status == EmployeeLeaveStatusType.Pending || leave.Status == EmployeeLeaveStatusType.Reviewed) &&
				leave.StartDateOnly <= lastDay && leave.EndDateOnly >= firstDay
			orderby person.EmployeeName, leave.StartDateOnly, leave.Id
			select new PayrollUndecidedLeaveDto(leave.EmployeeId, person.EmployeeName, leave.StartDateOnly, leave.EndDateOnly));
	}
}
