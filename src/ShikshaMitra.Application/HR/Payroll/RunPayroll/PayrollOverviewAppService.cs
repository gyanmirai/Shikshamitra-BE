using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

[RemoteService(false)]
[Authorize]
public class PayrollOverviewAppService(
	PayrollCycleReader cycleReader,
	PayrollMonthCoverageReader coverage,
	PayrollScopedEmployeeResolver scopeResolver,
	PayrollAcademicYearScopeResolver academicYears,
	ISalarySlipRepository slips,
	IRepository<PayrollPreviewEmployee, Guid> employees) : ApplicationService, IPayrollOverviewAppService
{
	private const int TrendMonths = 6;

	public virtual async Task<PayrollOverviewDto> GetAsync(PayrollPreviewMonthInput input)
	{
		var capabilities = await ReadCapabilitiesAsync();
		if (!capabilities.CanViewCycle && !capabilities.CanViewIssuedAmounts) throw new AbpAuthorizationException();

		var (year, number, month) = PayrollRunRules.ParseMonth(input.Month);
		var academicYearId = await academicYears.ResolveAsync(input.AcademicYearId, year, number);
		var staff = await scopeResolver.GetScopedEmployeeQueryAsync(includeUnknownStageEmployees: false);
		// Count and value each payment from the same scoped snapshot, including returned transfers.
		var settlement = await coverage.ReadSettlementAsync(month, staff, capabilities.CanViewIssuedAmounts);
		var cycle = capabilities.CanViewCycle
			? await cycleReader.ReadAsync(staff, month, academicYearId, settlement: settlement) : null;
		PayrollOverviewAmountsDto? amounts = capabilities.CanViewIssuedAmounts ? new(
			capabilities.CanViewWorkingAmounts ? await SumWorkingAsync(cycle?.WorkingRunId, staff) : null,
			settlement.IssuedNet, settlement.SettledNet) { UnderReviewNetPay = settlement.HeldNet } : null;
		var trend = amounts is null ? null : await ReadTrendAsync(staff, new DateOnly(year, number, 1), settlement);
		return new(month, new DateTimeOffset(Clock.Now.ToUniversalTime()), capabilities, cycle?.Counts, amounts, trend);
	}

	private async Task<PayrollOverviewCapabilitiesDto> ReadCapabilitiesAsync()
	{
		var canRun = await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View);
		return new(
			canRun || await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_Dashboard.View),
			canRun,
			canRun || await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View));
	}

	private async Task<decimal?> SumWorkingAsync(Guid? runId, IQueryable<Employee> staff)
	{
		if (runId is not Guid workingRunId) return null;
		var scoped = staff.Select(x => x.Id);
		return await AsyncExecuter.SumAsync((await employees.GetQueryableAsync())
			.Where(x => x.RunId == workingRunId && scoped.Contains(x.EmployeeId)).Select(x => x.NetPay)) ?? 0m;
	}

	/// <summary>Aggregate prior months in SQL without loading historical settlement evidence.</summary>
	private async Task<List<PayrollTrendPointDto>> ReadTrendAsync(IQueryable<Employee> staff, DateOnly lastMonth,
		PayrollSettlementSummary settlement)
	{
		var months = ListTrendMonths(lastMonth);
		var previous = months.Take(months.Count - 1).ToList();
		var scoped = staff.Select(x => x.Id);
		var history = await AsyncExecuter.ToListAsync((await slips.GetQueryableAsync())
			.Where(x => previous.Contains(x.MonthYear) && scoped.Contains(x.EmployeeId) &&
				(x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid))
			.GroupBy(x => x.MonthYear)
			.Select(group => new PayrollTrendPointDto(group.Key, group.Count(), group.Sum(x => x.NetSalary))));
		var byMonth = history.ToDictionary(x => x.Month);
		var trend = previous.Select(month => byMonth.GetValueOrDefault(month) ?? new PayrollTrendPointDto(month, 0, 0)).ToList();
		trend.Add(new(months[^1], settlement.SlipCount, settlement.IssuedNet));
		return trend;
	}

	private static List<string> ListTrendMonths(DateOnly lastMonth)
	{
		var earlier = Math.Min(TrendMonths - 1, (lastMonth.Year - 1) * 12 + lastMonth.Month - 1);
		return Enumerable.Range(0, earlier + 1)
			.Select(offset => lastMonth.AddMonths(offset - earlier).ToString("yyyy-MM", CultureInfo.InvariantCulture)).ToList();
	}
}
