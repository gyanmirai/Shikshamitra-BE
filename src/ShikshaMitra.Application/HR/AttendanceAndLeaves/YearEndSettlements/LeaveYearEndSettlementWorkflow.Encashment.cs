using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Policies;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public partial class LeaveYearEndSettlementWorkflow
{
	private sealed record PayrollMonthInputs(
		int Year,
		int Month,
		Guid? AcademicYearId,
		ILookup<Guid, EmployeePayrollComponent> Components)
	{
		public Dictionary<(Guid PolicyId, Guid CalendarId), decimal> BasisDays { get; } = new();
	}

	private async Task<decimal> CalculateEncashmentAmountAsync(
		Guid employeeId,
		string payrollMonth,
		decimal encashedDays,
		List<string> issues,
		Guid[] employeeIds,
		Dictionary<string, PayrollMonthInputs> inputsByMonth)
	{
		try
		{
			if (!inputsByMonth.TryGetValue(payrollMonth, out var inputs))
			{
				var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(payrollMonth);
				var calendar = await payrollCalendarResolver.ResolveAsync(year, month);
				var applicableComponents = await payrollComponentRepository.GetByEmployeeIdsAsync(employeeIds);
				var resolvedComponents = await componentVersionResolver.ResolveByEmployeeAsync(
					applicableComponents, internalMonthYear);
				inputs = new PayrollMonthInputs(year, month, calendar.AcademicYearId, resolvedComponents);
				inputsByMonth.Add(payrollMonth, inputs);
			}

			var resolved = await hrPolicyResolver.ResolveAsync(
				employeeId,
				PayrollRunRules.GetPayrollPolicyResolutionDate(inputs.Year, inputs.Month),
				inputs.AcademicYearId);
			var key = (resolved.PayrollPolicy.Id, resolved.PayrollWorkCalendarPolicy.Id);
			if (!inputs.BasisDays.TryGetValue(key, out var basisDays))
			{
				basisDays = await ResolveEncashmentBasisDaysAsync(resolved, inputs.Year, inputs.Month);
				inputs.BasisDays.Add(key, basisDays);
			}
			if (basisDays <= 0m)
			{
				issues.Add(LeaveYearEndSettlementIssueCodes.PayrollBasisMissing);
				return 0m;
			}

			var components = PayrollComponentMonthScope.FilterForMonth(
				inputs.Components[employeeId], inputs.Year, inputs.Month);
			var fullGross = components.Where(x => x.IsEarning).Sum(x => x.Amount);
			if (fullGross <= 0m)
			{
				issues.Add(LeaveYearEndSettlementIssueCodes.PayrollGrossMissing);
				return 0m;
			}

			return Math.Round(fullGross / basisDays * encashedDays, 2, MidpointRounding.AwayFromZero);
		}
		catch (BusinessException ex) when (PayrollRunRules.IsPayrollPolicySetupException(ex))
		{
			issues.Add(LeaveYearEndSettlementIssueCodes.PayrollPreviewRequired);
			return 0m;
		}
	}

	private async Task<decimal> ResolveEncashmentBasisDaysAsync(HrResolvedPolicies resolved, int year, int month)
	{
		var holidays = await payrollBasisPreviewResolver.GetIncludedWorkCalendarHolidaysAsync(
			resolved.PayrollWorkCalendarPolicy.Id, year, month);
		var workingUnitsByDate = PayrollMonthCalendar.BuildWorkingUnitsByDate(
			year, month, holidays, resolved.PayrollPolicy.SaturdayWorkPolicy,
			resolved.PayrollPolicy.GetHolidayOverrides(), resolved.PayrollWorkCalendarPolicy);
		var issues = new List<string>();
		var basis = payrollBasisPreviewResolver.Resolve(
			resolved.PayrollPolicy, year, month, workingUnitsByDate, issues);
		// A fallback can illustrate a payroll preview, but cannot authorize an encashment amount.
		return issues.Count == 0 ? basis.BasisDays : 0m;
	}

	private async Task ApplyPayrollPostingIssuesAsync(IEnumerable<LeaveYearEndSettlementItem> items)
	{
		var itemsByMonth = items.Where(x => !x.HasIssues && x.EncashedDays > 0m).GroupBy(x => x.PayrollMonth);
		foreach (var monthItems in itemsByMonth)
		{
			var payrollMonth = monthItems.Key;
			if (string.IsNullOrWhiteSpace(payrollMonth))
			{
				foreach (var item in monthItems)
				{
					item.SetIssueCodes([LeaveYearEndSettlementIssueCodes.PayrollPreviewRequired]);
				}
				continue;
			}

			var employeeIds = monthItems.Select(x => x.EmployeeId).ToArray();
			var query = await payrollRunItemSnapshotRepository.GetQueryableAsync();
			var lockedIds = (await asyncExecuter.ToListAsync(query
				.Where(x => x.MonthYear == payrollMonth && x.IsLocked && Enumerable.Contains(employeeIds, x.EmployeeId))
				.Select(x => x.EmployeeId))).ToHashSet();
			foreach (var item in monthItems)
			{
				var issues = new List<string>();
				if (lockedIds.Contains(item.EmployeeId))
				{
					issues.Add(LeaveYearEndSettlementIssueCodes.PayrollLocked);
				}
				if (item.Amount <= 0m)
				{
					issues.Add(LeaveYearEndSettlementIssueCodes.PayrollGrossMissing);
				}
				item.SetIssueCodes(issues);
			}
		}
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
