using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Employees;

/// <summary>Lists the records a last working day touches, so they are seen before the exit is confirmed.</summary>
public class EmployeeExitImpactReader(
	IRepository<EmployeeAttendance, Guid> attendance,
	LeaveEarlyReturnService leaves,
	RehirePayOverlapService pay,
	ISalarySlipRepository slips,
	FinalSettlementPoster finalSettlements,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	public async Task<EmployeeExitImpactDto> ReadAsync(Guid employeeId, DateOnly lastDay)
	{
		var (open, locked) = await finalSettlements.ReadAsync(employeeId);
		var later = await queries.FirstOrDefaultAsync((await attendance.GetQueryableAsync())
			.Where(x => x.EmployeeId == employeeId && x.AttendanceDate > lastDay)
			.GroupBy(x => x.EmployeeId)
			.Select(x => new { Count = x.Count(), First = x.Min(y => y.AttendanceDate), Last = x.Max(y => y.AttendanceDate) }));
		return new EmployeeExitImpactDto
		{
			LastDay = lastDay,
			AttendanceAfterLastDayCount = later?.Count ?? 0,
			FirstAttendanceAfterLastDay = later?.First,
			LastAttendanceAfterLastDay = later?.Last,
			Leaves = (await leaves.PlanExitAsync(employeeId, lastDay)).Select(plan => new EmployeeExitLeaveDto
			{
				StartDate = plan.Leave.StartDateOnly,
				EndDate = plan.Leave.EndDateOnly,
				Status = plan.Leave.Status.ToString().ToUpperInvariant(),
				Action = ToWire(plan.Action)
			}).ToList(),
			PaidMonths = await ReadPaidMonthsAsync(employeeId, lastDay),
			OpenSettlementMonth = open?.PayMonth,
			LockedSettlementMonths = locked.Select(x => x.PayMonth).ToList()
		};
	}

	private async Task<System.Collections.Generic.List<EmployeeExitPaidMonthDto>> ReadPaidMonthsAsync(Guid employeeId, DateOnly lastDay)
	{
		var first = lastDay.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
		var issued = await queries.ToListAsync((await slips.GetQueryableAsync())
			.Where(x => x.EmployeeId == employeeId && string.Compare(x.MonthYear, first) >= 0 &&
				(x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid))
			.OrderBy(x => x.MonthYear).Select(x => new { x.MonthYear, x.Status }));
		var result = new System.Collections.Generic.List<EmployeeExitPaidMonthDto>();
		foreach (var slip in issued)
		{
			var paidUntil = await pay.FindPaidUntilAsync(employeeId, slip.MonthYear);
			// Pay that already stops at the last day needs no correction.
			if (paidUntil <= lastDay) continue;
			result.Add(new EmployeeExitPaidMonthDto
			{ Month = slip.MonthYear, IsPaid = slip.Status == SalarySlipStatus.Paid, PaidUntil = paidUntil });
		}
		return result;
	}

	private static string ToWire(ExitLeaveAction action) => action switch
	{
		ExitLeaveAction.Cancel => "CANCEL",
		ExitLeaveAction.Shorten => "SHORTEN",
		ExitLeaveAction.CreditReview => "CREDIT_REVIEW",
		_ => "UNCHANGED"
	};
}
