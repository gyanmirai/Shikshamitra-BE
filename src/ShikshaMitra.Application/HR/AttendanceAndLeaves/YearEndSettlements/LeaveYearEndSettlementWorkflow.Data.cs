using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public partial class LeaveYearEndSettlementWorkflow
{
	private async Task<List<(Employee Employee, LeavePolicy Policy, LeavePolicyRule Rule)>> ResolveDraftSourcesAsync(
		IReadOnlyCollection<Employee> employees,
		AcademicYear sourceYear)
	{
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

		return sources;
	}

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

	private static bool IsPolicyResolutionSkip(BusinessException ex) =>
		ex.Code is
			HRErrorCodes.DefaultLeavePolicyRequired or
			HRErrorCodes.LeavePolicyNotFound or
			HRErrorCodes.LeavePolicyInactive or
			HRErrorCodes.HrPolicyAssignmentAcademicYearMismatch;

	private async Task ReplaceDraftItemsAsync(
		IReadOnlyCollection<LeaveYearEndSettlementItem> existing,
		IReadOnlyCollection<LeaveYearEndSettlementItem> nextItems)
	{
		var existingIds = existing.Select(x => x.Id).ToHashSet();
		var nextIds = nextItems.Select(x => x.Id).ToHashSet();
		await itemRepository.DeleteManyAsync(existing.Where(x =>
			x.Status != LeaveYearEndSettlementItemStatus.Finalized && !nextIds.Contains(x.Id)));
		await itemRepository.UpdateManyAsync(nextItems.Where(x => existingIds.Contains(x.Id)));
		await itemRepository.InsertManyAsync(nextItems.Where(x => !existingIds.Contains(x.Id)));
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
			.OrderBy(x => x.CreationTime).ThenBy(x => x.Id));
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

	private async Task<bool> AwaitingYearEndAsync(DateTime endDate)
	{
		var zone = (await timeZones.ReadAsync()).Zone
			?? throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		var schoolToday = TimeZoneInfo.ConvertTimeFromUtc(clock.Now.ToUniversalTime(), zone).Date;
		return schoolToday <= endDate.Date;
	}
}
