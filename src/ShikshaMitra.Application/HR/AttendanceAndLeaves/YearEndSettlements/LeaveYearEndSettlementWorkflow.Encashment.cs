using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public partial class LeaveYearEndSettlementWorkflow
{
	private async Task<decimal> CalculateEncashmentAmountAsync(
		Employee employee,
		string payrollMonth,
		decimal encashedDays,
		List<string> issues)
	{
		try
		{
			var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(payrollMonth);
			var calendar = await payrollCalendarResolver.ResolveAsync(year, month);
			var resolvedPolicies = await hrPolicyResolver.ResolveAsync(
				employee.Id,
				PayrollRunRules.GetPayrollPolicyResolutionDate(year, month),
				calendar.AcademicYearId);
			var holidayOverrides = resolvedPolicies.PayrollPolicy.GetHolidayOverrides();
			var workCalendarHolidays = await payrollBasisPreviewResolver.GetIncludedWorkCalendarHolidaysAsync(
				resolvedPolicies.PayrollWorkCalendarPolicy.Id,
				year,
				month);
			var workingUnitsByDate = PayrollMonthCalendar.BuildWorkingUnitsByDate(
				year,
				month,
				workCalendarHolidays,
				resolvedPolicies.PayrollPolicy.SaturdayWorkPolicy,
				holidayOverrides,
				resolvedPolicies.PayrollWorkCalendarPolicy);
			var payrollPolicyIssues = new List<string>();
			var basis = payrollBasisPreviewResolver.Resolve(
				resolvedPolicies.PayrollPolicy,
				year,
				month,
				workingUnitsByDate,
				payrollPolicyIssues);
			// A fallback can illustrate a payroll preview, but cannot authorize an encashment amount.
			if (payrollPolicyIssues.Count > 0 || basis.BasisDays <= 0m)
			{
				issues.Add(LeaveYearEndSettlementIssueCodes.PayrollBasisMissing);
				return 0m;
			}

			var componentsByEmployee = await payrollComponentRepository.GetByEmployeeIdsAsync(new[] { employee.Id });
			var resolvedComponentsByEmployee = await componentVersionResolver.ResolveByEmployeeAsync(
				componentsByEmployee,
				internalMonthYear);
			var components = PayrollComponentMonthScope.FilterForMonth(
				resolvedComponentsByEmployee[employee.Id],
				year,
				month);
			var fullGross = components.Where(x => x.IsEarning).Sum(x => x.Amount);
			if (fullGross <= 0m)
			{
				issues.Add(LeaveYearEndSettlementIssueCodes.PayrollGrossMissing);
				return 0m;
			}

			return Math.Round(fullGross / basis.BasisDays * encashedDays, 2, MidpointRounding.AwayFromZero);
		}
		catch (BusinessException ex) when (PayrollRunRules.IsPayrollPolicySetupException(ex))
		{
			issues.Add(LeaveYearEndSettlementIssueCodes.PayrollPreviewRequired);
			return 0m;
		}
	}

	private async Task<List<string>> ResolvePayrollPostingIssuesAsync(LeaveYearEndSettlementItem item)
	{
		var issues = new List<string>();
		if (string.IsNullOrWhiteSpace(item.PayrollMonth))
		{
			issues.Add(LeaveYearEndSettlementIssueCodes.PayrollPreviewRequired);
			return issues;
		}

		var query = await payrollRunItemSnapshotRepository.GetQueryableAsync();
		var snapshot = await asyncExecuter.FirstOrDefaultAsync(query.Where(x =>
			x.MonthYear == item.PayrollMonth &&
			x.EmployeeId == item.EmployeeId));
		if (snapshot?.IsLocked == true)
		{
			issues.Add(LeaveYearEndSettlementIssueCodes.PayrollLocked);
		}

		if (item.Amount <= 0m)
		{
			issues.Add(LeaveYearEndSettlementIssueCodes.PayrollGrossMissing);
		}

		return issues;
	}

	private static string? ResolvePayrollMonth(LeaveEncashmentTiming? timing, DateTime academicYearEnd)
	{
		if (!timing.HasValue)
		{
			return null;
		}

		var month = new DateTime(academicYearEnd.Year, academicYearEnd.Month, 1);
		if (timing.Value == LeaveEncashmentTiming.NextPayroll)
		{
			month = month.AddMonths(1);
		}

		return month.ToString("yyyy-MM");
	}
}
