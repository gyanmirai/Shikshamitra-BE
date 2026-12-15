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
	private async Task<Guid?> ResolveTargetPaidRuleIdAsync(
		Guid employeeId,
		AcademicYear targetYear,
		List<string> issues)
	{
		try
		{
			var targetPolicies = await hrPolicyResolver.ResolveAsync(employeeId, targetYear.StartDate.Date, targetYear.Id);
			var targetRule = targetPolicies.LeavePolicy?.Rules.FirstOrDefault(rule =>
				rule.IsActive &&
				rule.PaidType == LeavePaidType.Paid &&
				!rule.IsUnlimited);
			if (targetRule == null)
			{
				issues.Add(LeaveYearEndSettlementIssueCodes.MissingTargetPaidRule);
				return null;
			}

			return targetRule.Id;
		}
		catch (BusinessException ex) when (IsPolicyResolutionSkip(ex))
		{
			issues.Add(LeaveYearEndSettlementIssueCodes.MissingTargetPaidRule);
			return null;
		}
	}

	private async Task ReplaceDraftItemsAsync(Guid runId, IReadOnlyCollection<LeaveYearEndSettlementItem> nextItems)
	{
		var existing = await GetItemsAsync(runId);
		var nextIds = nextItems.Select(x => x.Id).ToHashSet();
		foreach (var stale in existing.Where(x =>
			         x.Status != LeaveYearEndSettlementItemStatus.Finalized &&
			         !nextIds.Contains(x.Id)))
		{
			await itemRepository.DeleteAsync(stale, autoSave: false);
		}

		foreach (var item in nextItems)
		{
			if (existing.Any(x => x.Id == item.Id))
			{
				await itemRepository.UpdateAsync(item, autoSave: false);
			}
			else
			{
				await itemRepository.InsertAsync(item, autoSave: false);
			}
		}

		await unitOfWorkManager.Current!.SaveChangesAsync();
	}

	private async Task<LeaveYearEndSettlementRun?> FindRunAsync(Guid academicYearId)
	{
		var query = await runRepository.GetQueryableAsync();
		return await asyncExecuter.FirstOrDefaultAsync(query.Where(x => x.AcademicYearId == academicYearId));
	}

	private async Task<LeaveYearEndSettlementRun> GetRunOrThrowAsync(Guid runId)
	{
		var query = await runRepository.GetQueryableAsync();
		return await asyncExecuter.FirstOrDefaultAsync(query.Where(x => x.Id == runId))
			?? throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementNotFound)
				.WithData("runId", runId);
	}

	private async Task<List<LeaveYearEndSettlementItem>> GetItemsAsync(Guid runId)
	{
		var query = await itemRepository.GetQueryableAsync();
		return await asyncExecuter.ToListAsync(query
			.Where(x => x.RunId == runId)
			.OrderBy(x => x.CreationTime));
	}

	private async Task<AcademicYear?> FindTargetAcademicYearAsync(AcademicYear sourceYear)
	{
		var query = await academicYearRepository.GetQueryableAsync();
		return await asyncExecuter.FirstOrDefaultAsync(query
			.Where(x => x.StartDate.Date > sourceYear.EndDate.Date)
			.OrderBy(x => x.StartDate));
	}

	private async Task<List<Employee>> GetActiveEmployeesForYearEndAsync(AcademicYear academicYear)
	{
		var targetDate = DateOnly.FromDateTime(academicYear.EndDate.Date);
		var query = await employeeRepository.GetQueryableAsync();
		var employees = await asyncExecuter.ToListAsync(query.Where(x =>
			!x.DateOfJoining.HasValue || x.DateOfJoining.Value <= targetDate));
		return employees
			.Where(employee => EmployeeLifecycleEligibility.IsAttendanceEligibleOnDate(
				employee.EmployeeStatusType,
				employee.StatusEffectiveDate,
				employee.StatusLastChangedAt,
				targetDate))
			.OrderBy(x => x.EmployeeName)
			.ThenBy(x => x.EmployeeCode)
			.ToList();
	}

	private async Task<Dictionary<Guid, Employee>> GetEmployeeLookupAsync(IReadOnlyCollection<Guid> employeeIds)
	{
		if (employeeIds.Count == 0)
		{
			return new Dictionary<Guid, Employee>();
		}

		var query = await employeeRepository.GetQueryableAsync();
		return (await asyncExecuter.ToListAsync(query.Where(x => employeeIds.Contains(x.Id))))
			.ToDictionary(x => x.Id);
	}
}
