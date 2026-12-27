using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollMonthCoverageReader(ISalarySlipRepository slips, IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<IQueryable<SalarySlip>> GetIssuedAsync(string month, IQueryable<Employee> staff)
	{
		var scope = staff.Select(x => x.Id);
		return (await slips.GetQueryableAsync()).Where(x => x.MonthYear == month && scope.Contains(x.EmployeeId) &&
			(x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid));
	}

	internal async Task<PayrollSettlementSummary> ReadSettlementAsync(string month, IQueryable<Employee> staff, bool includeAmounts)
	{
		var issued = await GetIssuedAsync(month, staff);
		// Never select salary amounts for counts-only dashboard readers.
		var rows = includeAmounts
			? await queries.ToListAsync(issued.Select(x => new { x.EmployeeId, x.Status, x.ExtraProperties, Net = x.NetSalary }))
			: await queries.ToListAsync(issued.Select(x => new { x.EmployeeId, x.Status, x.ExtraProperties, Net = 0m }));
		var employees = new HashSet<Guid>();
		int paid = 0, underReview = 0;
		decimal settledNet = 0, heldNet = 0;
		foreach (var group in rows.GroupBy(x => x.EmployeeId))
		{
			employees.Add(group.Key);
			if (group.Any(x => SalarySlip.HasPendingPaymentException(x.ExtraProperties)))
			{
				underReview++;
				heldNet += group.Sum(x => x.Net);
			}
			else if (group.All(x => x.Status == SalarySlipStatus.Paid))
			{
				paid++;
				settledNet += group.Sum(x => x.Net);
			}
		}
		return new(employees, paid, underReview, rows.Sum(x => x.Net), settledNet, heldNet, rows.Count);
	}

	internal async Task<(int EligibleOrIssued, int Issued)> ReadAsync(string month, IQueryable<Employee> staff)
	{
		var (year, number, period) = PayrollRunRules.ParseMonth(month);
		var eligible = await PayrollScopedEmployeeResolver.ReadEligibleIdsAsync(staff, year, number, queries);
		var issued = await queries.ToListAsync((await GetIssuedAsync(period, staff)).Select(x => x.EmployeeId).Distinct());
		return (eligible.Union(issued).Count(), issued.Count);
	}
}

internal sealed record PayrollSettlementSummary(HashSet<Guid> Employees, int Paid, int UnderReview,
	decimal IssuedNet, decimal SettledNet, decimal HeldNet, int SlipCount);
