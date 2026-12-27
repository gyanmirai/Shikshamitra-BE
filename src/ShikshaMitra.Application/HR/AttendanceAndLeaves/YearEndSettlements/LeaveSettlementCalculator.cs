using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public class LeaveSettlementCalculator(
	LeaveBalanceUnitService leaveBalanceUnitService,
	LeaveWorkCalendarUnitService leaveWorkCalendarUnitService,
	HrPolicyResolver hrPolicyResolver,
	LeaveCarryForwardBalanceReader carryForwardBalanceReader,
	IGuidGenerator guidGenerator,
	ICurrentTenant currentTenant,
	LeaveSettlementPolicyResolver policy,
	LeaveEncashmentCalculator encashment) : ITransientDependency
{
	internal async Task<List<LeaveYearEndSettlementItem>> BuildDraftItemsAsync(
		LeaveYearEndSettlementRun run,
		AcademicYear sourceYear,
		AcademicYear? targetYear,
		IReadOnlyCollection<Employee> employees,
		IReadOnlyCollection<LeaveYearEndSettlementItem> existingItems)
	{
		var result = new List<LeaveYearEndSettlementItem>();
		var existingByKey = existingItems
			.Where(x => x.Status != LeaveYearEndSettlementItemStatus.Finalized)
			.ToDictionary(x => (x.EmployeeId, x.SourceLeavePolicyRuleId));

		using var policyBatch = hrPolicyResolver.BeginReadBatch(employees);
		var sources = await policy.ResolveDraftSourcesAsync(employees, sourceYear);
		if (sources.Count == 0)
		{
			return result;
		}

		var employeeIds = sources.Select(x => x.Employee.Id).ToArray();
		using var balances = await leaveBalanceUnitService.BeginReadBatchAsync(employeeIds, sourceYear.Id);
		using var carryForward = await carryForwardBalanceReader.BeginReadBatchAsync(employeeIds, sourceYear.Id);
		using var workCalendars = leaveWorkCalendarUnitService.BeginReadBatch();
		var payrollInputsByMonth = new Dictionary<string, LeaveEncashmentCalculator.PayrollMonthInputs>();

		foreach (var (employee, sourcePolicy, sourceRule) in sources)
		{
			var issues = new List<string>();
			var unitsByType = await leaveBalanceUnitService.GetBalanceUnitsByYearAndPaidTypeAsync(
				employee.Id, sourceYear.Id, [sourceRule.PaidType]);
			unitsByType.TryGetValue(sourceRule.PaidType, out var units);
			var approvedUsed = units?.ApprovedDays ?? 0m;
			var pending = units?.PendingDays ?? 0m;
			if (pending > 0m)
			{
				issues.Add(LeaveYearEndSettlementIssueCodes.PendingLeave);
			}

			if (units?.PendingCreditDays > 0m)
				issues.Add(LeaveYearEndSettlementIssueCodes.PendingLeaveCredit);

			var carryIn = (await carryForwardBalanceReader.GetPaidSettlementAsync(employee.Id, sourceYear.Id)).CarryIn;
			var accrued = LeaveAccrualCalculator.CalculateAccruedDays(
				sourcePolicy,
				sourceRule,
				sourceYear.StartDate,
				sourceYear.EndDate,
				employee.DateOfJoining,
				sourceYear.EndDate.Date) ?? 0m;
			var allocation = LeaveSettlementAllocation.Calculate(accrued, carryIn, approvedUsed,
				sourceRule.CarryForward, sourceRule.CarryForwardLimit, sourceRule.Encashable);
			Guid? targetRuleId = null;
			var carryIssues = new List<string>();
			if (allocation.Carried > 0m)
			{
				if (targetYear == null)
				{
					carryIssues.Add(LeaveYearEndSettlementIssueCodes.MissingTargetAcademicYear);
				}
				else
				{
					targetRuleId = await policy.ResolveTargetPaidRuleIdAsync(employee.Id, targetYear, carryIssues);
				}

				if (targetRuleId == null)
				{
					allocation = allocation.WithoutTarget(sourceRule.Encashable);
					if (!sourceRule.Encashable)
					{
						issues.AddRange(carryIssues);
					}
				}
			}

			var encashedDays = allocation.Encashed;
			var payrollMonth = encashedDays > 0m
				? LeaveEncashmentCalculator.ResolvePayrollMonth(sourceRule.EncashmentTiming, sourceYear.EndDate)
				: null;
			var amount = 0m;
			if (encashedDays > 0m && payrollMonth != null)
			{
				amount = await encashment.CalculateEncashmentAmountAsync(employee.Id, payrollMonth, encashedDays, issues,
					employeeIds, payrollInputsByMonth);
			}

			var key = (employee.Id, sourceRule.Id);
			var item = existingByKey.TryGetValue(key, out var existing)
				? existing
				: new LeaveYearEndSettlementItem(
					guidGenerator.Create(),
					currentTenant.Id,
					run.Id,
					sourceYear.Id,
					targetYear?.Id,
					employee.Id,
					sourcePolicy.Id,
					sourceRule.Id);

			item.UpdateDraft(
				targetYear?.Id,
				targetRuleId,
				RoundDays(accrued),
				RoundDays(carryIn),
				RoundDays(approvedUsed),
				RoundDays(pending),
				RoundDays(allocation.Unused),
				RoundDays(allocation.Carried),
				RoundDays(encashedDays),
				RoundDays(allocation.Forfeited),
				payrollMonth,
				Math.Round(amount, 2, MidpointRounding.AwayFromZero),
				issues);
			result.Add(item);
		}

		await encashment.ApplyPayrollPostingIssuesAsync(result);
		return result;
	}

	private static decimal RoundDays(decimal value) =>
		Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
