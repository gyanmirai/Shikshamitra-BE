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
	private async Task<(List<LeaveYearEndSettlementItem> Items, List<Employee> Employees)> RefreshDraftRunAsync(
		LeaveYearEndSettlementRun run,
		AcademicYear sourceYear,
		AcademicYear? targetYear,
		DateTime previewedAt,
		bool isNew)
	{
		if (isNew)
		{
			await runRepository.InsertAsync(run, autoSave: true);
		}

		var employees = await GetActiveEmployeesForYearEndAsync(sourceYear);
		var existingItems = isNew ? [] : await GetItemsAsync(run.Id);
		var draftItems = await BuildDraftItemsAsync(run, sourceYear, targetYear, employees, existingItems);
		await ReplaceDraftItemsAsync(existingItems, draftItems);
		run.Refresh(targetYear?.Id, previewedAt, draftItems);
		await runRepository.UpdateAsync(run, autoSave: true);
		return (draftItems, employees);
	}

	private async Task<List<LeaveYearEndSettlementItem>> BuildDraftItemsAsync(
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
		var sources = new List<(Employee Employee, LeavePolicy Policy, LeavePolicyRule Rule)>();
		foreach (var employee in employees)
		{
			HrResolvedPolicies sourcePolicies;
			try
			{
				sourcePolicies = await hrPolicyResolver.ResolveAsync(employee.Id, sourceYear.EndDate.Date, sourceYear.Id);
			}
			catch (BusinessException ex) when (IsPolicyResolutionSkip(ex))
			{
				continue;
			}

			var sourcePolicy = sourcePolicies.LeavePolicy;
			var sourceRule = sourcePolicy?.Rules.FirstOrDefault(rule =>
				rule.IsActive &&
				rule.PaidType == LeavePaidType.Paid &&
				!rule.IsUnlimited &&
				(rule.CarryForward || rule.Encashable));
			if (sourcePolicy == null || sourceRule == null)
			{
				continue;
			}

			sources.Add((employee, sourcePolicy, sourceRule));
		}

		if (sources.Count == 0)
		{
			return result;
		}

		var employeeIds = sources.Select(x => x.Employee.Id).ToArray();
		var sourceRuleIds = sources.Select(x => x.Rule.Id).Distinct().ToArray();
		using var balances = await leaveBalanceUnitService.BeginReadBatchAsync(employeeIds, sourceRuleIds);
		using var carryForward = await carryForwardBalanceReader.BeginReadBatchAsync(employeeIds, sourceYear.Id);
		using var workCalendars = leaveWorkCalendarUnitService.BeginReadBatch();
		var payrollInputsByMonth = new Dictionary<string, PayrollMonthInputs>();

		foreach (var (employee, sourcePolicy, sourceRule) in sources)
		{
			var issues = new List<string>();
			var unitsByRule = await leaveBalanceUnitService.GetBalanceUnitsByRuleAsync(
				employee.Id,
				new[] { sourceRule.Id });
			unitsByRule.TryGetValue(sourceRule.Id, out var units);
			var approvedUsed = units?.ApprovedDays ?? 0m;
			var pending = units?.PendingDays ?? 0m;
			if (pending > 0m)
			{
				issues.Add(LeaveYearEndSettlementIssueCodes.PendingLeave);
			}

			var carryIn = (await carryForwardBalanceReader.GetCarryInByRuleAsync(
					employee.Id,
					sourceYear.Id,
					new[] { sourceRule.Id }))
				.GetValueOrDefault(sourceRule.Id);
			var accrued = LeaveAccrualCalculator.CalculateAccruedDays(
				sourcePolicy,
				sourceRule,
				sourceYear.StartDate,
				sourceYear.EndDate,
				employee.DateOfJoining,
				sourceYear.EndDate.Date) ?? 0m;
			var available = accrued + carryIn;
			var unused = Math.Max(0m, available - approvedUsed);
			var carryLimit = sourceRule.CarryForwardLimit.HasValue
				? Math.Max(0m, sourceRule.CarryForwardLimit.Value)
				: unused;
			var intendedCarry = sourceRule.CarryForward ? Math.Min(unused, carryLimit) : 0m;
			Guid? targetRuleId = null;
			var carryIssues = new List<string>();
			if (intendedCarry > 0m)
			{
				if (targetYear == null)
				{
					carryIssues.Add(LeaveYearEndSettlementIssueCodes.MissingTargetAcademicYear);
				}
				else
				{
					targetRuleId = await ResolveTargetPaidRuleIdAsync(employee.Id, targetYear, carryIssues);
				}

				if (targetRuleId == null)
				{
					intendedCarry = 0m;
					if (!sourceRule.Encashable)
					{
						issues.AddRange(carryIssues);
					}
				}
			}

			var encashedDays = sourceRule.Encashable
				? Math.Max(0m, unused - intendedCarry)
				: 0m;
			var payrollMonth = encashedDays > 0m
				? ResolvePayrollMonth(sourceRule.EncashmentTiming, sourceYear.EndDate)
				: null;
			var amount = 0m;
			if (encashedDays > 0m && payrollMonth != null)
			{
				amount = await CalculateEncashmentAmountAsync(employee.Id, payrollMonth, encashedDays, issues,
					employeeIds, payrollInputsByMonth);
			}

			var forfeited = Math.Max(0m, unused - intendedCarry - encashedDays);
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
				RoundDays(unused),
				RoundDays(intendedCarry),
				RoundDays(encashedDays),
				RoundDays(forfeited),
				payrollMonth,
				Math.Round(amount, 2, MidpointRounding.AwayFromZero),
				issues);
			result.Add(item);
		}

		await ApplyPayrollPostingIssuesAsync(result);
		return result;
	}

	private static bool IsPolicyResolutionSkip(BusinessException ex) =>
		ex.Code is
			HRErrorCodes.DefaultLeavePolicyRequired or
			HRErrorCodes.LeavePolicyNotFound or
			HRErrorCodes.LeavePolicyInactive or
			HRErrorCodes.HrPolicyAssignmentAcademicYearMismatch;

	private static decimal RoundDays(decimal value) =>
		Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
