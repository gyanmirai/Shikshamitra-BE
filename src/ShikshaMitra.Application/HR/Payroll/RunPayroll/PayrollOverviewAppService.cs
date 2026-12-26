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
		var cycle = capabilities.CanViewCycle ? await cycleReader.ReadAsync(staff, month, academicYearId) : null;
		var issued = capabilities.CanViewIssuedAmounts ? await ReadIssuedAsync(staff, new DateOnly(year, number, 1)) : null;
		PayrollOverviewAmountsDto? amounts = issued is null ? null : new(
			capabilities.CanViewWorkingAmounts ? await SumWorkingAsync(cycle?.WorkingRunId, staff) : null,
			issued.Where(x => x.Month == month).Sum(x => x.NetPay),
			issued.Where(x => x.Month == month && x.IsPaid).Sum(x => x.NetPay));
		return new(month, new DateTimeOffset(Clock.Now.ToUniversalTime()), capabilities, cycle?.Counts, amounts,
			issued is null ? null : BuildTrend(new DateOnly(year, number, 1), issued));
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

	/// <summary>One grouped read covers the selected month and the trend.</summary>
	private async Task<List<IssuedMonth>> ReadIssuedAsync(IQueryable<Employee> staff, DateOnly lastMonth)
	{
		var months = ListTrendMonths(lastMonth);
		var scoped = staff.Select(x => x.Id);
		return await AsyncExecuter.ToListAsync((await slips.GetQueryableAsync())
			.Where(x => months.Contains(x.MonthYear) && scoped.Contains(x.EmployeeId) &&
				(x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid))
			.GroupBy(x => new { x.MonthYear, x.Status })
			.Select(group => new IssuedMonth(group.Key.MonthYear, group.Key.Status == SalarySlipStatus.Paid,
				group.Count(), group.Sum(x => x.NetSalary))));
	}

	private static List<PayrollTrendPointDto> BuildTrend(DateOnly lastMonth, List<IssuedMonth> issued)
	{
		var byMonth = issued.ToLookup(x => x.Month);
		return ListTrendMonths(lastMonth).Select(month => new PayrollTrendPointDto(
			month, byMonth[month].Sum(x => x.StaffCount), byMonth[month].Sum(x => x.NetPay))).ToList();
	}

	private static List<string> ListTrendMonths(DateOnly lastMonth)
	{
		var earlier = Math.Min(TrendMonths - 1, (lastMonth.Year - 1) * 12 + lastMonth.Month - 1);
		return Enumerable.Range(0, earlier + 1)
			.Select(offset => lastMonth.AddMonths(offset - earlier).ToString("yyyy-MM", CultureInfo.InvariantCulture)).ToList();
	}

	private sealed record IssuedMonth(string Month, bool IsPaid, int StaffCount, decimal NetPay);
}
