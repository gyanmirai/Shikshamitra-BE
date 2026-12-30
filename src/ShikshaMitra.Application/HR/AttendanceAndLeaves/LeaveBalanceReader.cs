using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class LeaveBalanceReader(
	LeaveBalanceUnitService leaveBalanceUnitService,
	IEmployeeRepository employeeRepository,
	IAcademicYearRepository academicYearRepository,
	LeaveActorAccessService leaveActorAccessService,
	HrPolicyResolver hrPolicyResolver,
	LeaveCarryForwardBalanceReader carryForwardBalanceReader,
	HrSchoolClock schoolClock)
	: ITransientDependency
{
	public async Task<LeaveBalanceListDto> GetBalancesAsync(Guid academicYearId, Guid? forEmployeeId)
	{
		var actorContext = await leaveActorAccessService.ResolveContextAsync();
		var targetId = forEmployeeId ?? actorContext.ActorEmployeeId;
		if (!targetId.HasValue)
		{
			throw new BusinessException(HRErrorCodes.LeaveTargetEmployeeRequired);
		}

		await leaveActorAccessService.EnsureActorCanAccessEmployeeAsync(targetId.Value);
		return await GetBalancesForAuthorizedEmployeeAsync(academicYearId, targetId.Value);
	}

	internal async Task<LeaveBalanceListDto> GetBalancesForAuthorizedEmployeeAsync(
		Guid academicYearId,
		Guid employeeId)
	{
		var academicYear = await academicYearRepository.GetAsync(academicYearId);
		var targetId = employeeId;
		var targetEmployee = await employeeRepository.GetAsync(targetId);
		using var policies = hrPolicyResolver.BeginReadBatch([targetEmployee], restrictAssignmentsToPage: true);
		using var calendars = leaveBalanceUnitService.BeginCalendarReadBatch([targetEmployee]);
		return await CalculateAsync(academicYear, targetEmployee, (await schoolClock.ReadAsync()).LocalDate);
	}

	internal async Task<Dictionary<Guid, LeaveBalanceListDto>> GetBalancesForAuthorizedEmployeesAsync(Guid academicYearId, List<Employee> employees)
	{
		var year = await academicYearRepository.GetAsync(academicYearId);
		var ids = employees.Select(x => x.Id).ToArray();
		using var policies = hrPolicyResolver.BeginReadBatch(employees);
		using var units = await leaveBalanceUnitService.BeginReadBatchAsync(ids, academicYearId);
		using var carry = await carryForwardBalanceReader.BeginReadBatchAsync(ids, academicYearId);
		using var calendars = leaveBalanceUnitService.BeginCalendarReadBatch(employees);
		var result = new Dictionary<Guid, LeaveBalanceListDto>();
		var today = (await schoolClock.ReadAsync()).LocalDate;
		foreach (var employee in employees) result[employee.Id] = await CalculateAsync(year, employee, today);
		return result;
	}
	private async Task<LeaveBalanceListDto> CalculateAsync(AcademicYear academicYear, Employee targetEmployee, DateTime today)
	{
		var targetId = targetEmployee.Id;
		var academicYearId = academicYear.Id;

		var asOf = today;
		if (asOf < academicYear.StartDate.Date) asOf = academicYear.StartDate.Date;
		if (asOf > academicYear.EndDate.Date) asOf = academicYear.EndDate.Date;
		var resolved = await hrPolicyResolver.ResolveAsync(
			targetId,
			asOf,
			academicYearId);
		var policy = resolved.LeavePolicy
			?? throw new BusinessException(HRErrorCodes.LeavePolicyNotFound);

		var activeRules = policy.Rules
			.Where(rule => rule.IsActive)
			.ToList();
		var unitsByPaidType = await leaveBalanceUnitService.GetBalanceUnitsByYearAndPaidTypeAsync(
			targetId,
			academicYearId,
			activeRules.Select(rule => rule.PaidType).ToList());
		var settlement = await carryForwardBalanceReader.GetPaidSettlementAsync(targetId, academicYearId);

		var items = new List<LeaveBalanceItemDto>();
		foreach (var rule in activeRules)
		{
			unitsByPaidType.TryGetValue(rule.PaidType, out var units);
			var used = units?.ApprovedDays ?? 0;
			var pending = units?.PendingDays ?? 0;
			var paid = rule.PaidType == LeavePaidType.Paid;
			var carryIn = paid ? settlement.CarryIn : 0m;
			var accrued = LeaveAccrualCalculator.CalculateAccruedDays(
				policy,
				rule,
				academicYear.StartDate,
				academicYear.EndDate,
				targetEmployee.DateOfJoining,
				today);
			var remaining = rule.IsUnlimited
				? null
				: (decimal?) ((accrued ?? 0m) + carryIn - used);

			items.Add(new LeaveBalanceItemDto
			{
				LeavePolicyId = policy.Id,
				LeavePolicyRuleId = rule.Id,
				PolicyName = policy.PolicyName,
				PaidType = LeavePolicyProjection.ToPaidType(rule.PaidType),
				EntitlementMode = LeavePolicyProjection.ToEntitlementMode(rule.EntitlementMode),
				EntitledDays = rule.LeaveCount,
				AccruedDays = accrued,
				CarryForwardDays = carryIn,
				UsedDays = used,
				PendingDays = pending,
				RemainingDays = paid && settlement.IsClosed ? 0m : remaining,
				IsUnlimited = rule.IsUnlimited,
				AllowNegativeBalance = rule.AllowNegativeBalance
			});
		}

		return new LeaveBalanceListDto { Items = items };
	}
}
