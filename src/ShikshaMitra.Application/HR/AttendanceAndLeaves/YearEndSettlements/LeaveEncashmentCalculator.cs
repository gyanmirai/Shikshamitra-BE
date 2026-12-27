using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Policies;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public class LeaveEncashmentCalculator(
	PayrollCompensationRevisionResolver compensationRevisionResolver,
	IRepository<PayrollRunItemSnapshot, Guid> payrollRunItemSnapshotRepository,
	HrPolicyResolver hrPolicyResolver,
	PayrollCalendarResolver payrollCalendarResolver,
	PayrollDayPriceReader payrollDayPriceReader,
	IAsyncQueryableExecuter asyncExecuter) : ITransientDependency
{
	internal sealed record PayrollMonthInputs(
		int Year,
		int Month,
		Guid? AcademicYearId,
		IReadOnlyDictionary<Guid, decimal> GrossByEmployee)
	{
		public Dictionary<(Guid PolicyId, Guid CalendarId), decimal> BasisDays { get; } = new();
	}

	internal async Task<decimal> CalculateEncashmentAmountAsync(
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
				var (year, month, _) = PayrollRunRules.ParseMonth(payrollMonth);
				var calendar = await payrollCalendarResolver.ResolveAsync(year, month);
				var gross = await compensationRevisionResolver.ResolveGrossAsync(employeeIds, year, month);
				inputs = new PayrollMonthInputs(year, month, calendar.AcademicYearId, gross);
				inputsByMonth.Add(payrollMonth, inputs);
			}

			var resolved = await hrPolicyResolver.ResolveAsync(
				employeeId,
				PayrollRunRules.GetPayrollPolicyResolutionDate(inputs.Year, inputs.Month),
				inputs.AcademicYearId);
			var key = (resolved.PayrollPolicy.Id, resolved.PayrollWorkCalendarPolicy.Id);
			if (!inputs.BasisDays.TryGetValue(key, out var basisDays))
			{
				basisDays = await payrollDayPriceReader.ReadBasisDaysAsync(resolved, inputs.Year, inputs.Month);
				inputs.BasisDays.Add(key, basisDays);
			}
			if (basisDays <= 0m)
			{
				issues.Add(LeaveYearEndSettlementIssueCodes.PayrollBasisMissing);
				return 0m;
			}

			if (!inputs.GrossByEmployee.TryGetValue(employeeId, out var fullGross) || fullGross <= 0m)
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

	internal async Task ApplyPayrollPostingIssuesAsync(IEnumerable<LeaveYearEndSettlementItem> items)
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

	internal static string? ResolvePayrollMonth(LeaveEncashmentTiming? timing, DateTime academicYearEnd)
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
