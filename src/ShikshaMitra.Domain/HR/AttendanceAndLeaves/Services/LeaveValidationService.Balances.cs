using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveValidationService
{
	public async Task EnsureSufficientLeaveBalanceAsync(
		Guid employeeId,
		Guid leavePolicyRuleId,
		DateTime startDate,
		DateTime endDate,
		bool halfDay = false)
	{
		var rule = await _leavePolicyRuleRepository.GetAsync(leavePolicyRuleId);
		var policy = await _leavePolicyRepository.GetWithRulesAsync(rule.LeavePolicyId)
			?? throw new BusinessException(HRErrorCodes.LeavePolicyNotFound);
		EnsureValidHalfDayRange(startDate, endDate, halfDay);
		var requestedUnits = await _leaveWorkCalendarUnitService.CalculateUnitsAsync(
			employeeId,
			startDate,
			endDate,
			halfDay,
			policy.AcademicYearId);
		await EnsureSufficientLeaveBalanceAsync(employeeId, policy, rule, requestedUnits, startDate);
	}

	public async Task EnsureSufficientLeaveBalanceAsync(
		Guid employeeId,
		LeavePolicy policy,
		LeavePolicyRule rule,
		DateTime startDate,
		DateTime endDate,
		bool halfDay = false)
	{
		EnsureValidHalfDayRange(startDate, endDate, halfDay);
		var requestedUnits = await _leaveWorkCalendarUnitService.CalculateUnitsAsync(
			employeeId,
			startDate,
			endDate,
			halfDay,
			policy.AcademicYearId);
		await EnsureSufficientLeaveBalanceAsync(employeeId, policy, rule, requestedUnits, startDate);
	}

	public async Task<decimal> GetRemainingLeaveBalanceAsync(
		Guid employeeId,
		Guid leavePolicyRuleId)
	{
		var rule = await _leavePolicyRuleRepository.FindAsync(leavePolicyRuleId);
		if (rule == null)
		{
			return 0;
		}

		var approvedDays = await _leaveBalanceUnitService.GetApprovedUsedByPolicyAndPaidTypeAsync(
			employeeId,
			rule.LeavePolicyId,
			rule.PaidType);

		if (rule.IsUnlimited)
		{
			return decimal.MaxValue;
		}

		var policy = await _leavePolicyRepository.GetWithRulesAsync(rule.LeavePolicyId);
		if (policy == null)
		{
			return 0;
		}

		var academicYear = await _academicYearRepository.GetAsync(policy.AcademicYearId);
		var employee = await _employeeRepository.GetAsync(employeeId);
		var accrued = LeaveAccrualCalculator.CalculateAccruedDays(
			policy,
			rule,
			academicYear.StartDate,
			academicYear.EndDate,
			employee.DateOfJoining,
			Clock.Now.Date);
		var carryIn = await GetCarryInAsync(employeeId, policy.AcademicYearId, rule.Id);

		return (accrued ?? 0m) + carryIn - approvedDays;
	}

	public async Task EnsureSufficientLeaveBalanceAsync(
		Guid employeeId,
		LeavePolicy policy,
		LeavePolicyRule rule,
		decimal requestedUnits,
		DateTime evaluationDate)
	{
		if (rule.IsUnlimited || rule.AllowNegativeBalance)
		{
			return;
		}

		var approvedDaysForRule = await _leaveBalanceUnitService.GetApprovedUsedByPolicyAndPaidTypeAsync(
			employeeId,
			rule.LeavePolicyId,
			rule.PaidType);
		var academicYear = await _academicYearRepository.GetAsync(policy.AcademicYearId);
		var employee = await _employeeRepository.GetAsync(employeeId);
		var accrued = LeaveAccrualCalculator.CalculateAccruedDays(
			policy,
			rule,
			academicYear.StartDate,
			academicYear.EndDate,
			employee.DateOfJoining,
			evaluationDate);
		var carryIn = await GetCarryInAsync(employeeId, policy.AcademicYearId, rule.Id);
		var remainingBalance = (accrued ?? 0m) + carryIn - approvedDaysForRule;
		if (requestedUnits > remainingBalance)
		{
			throw new BusinessException(HRErrorCodes.LeaveInsufficientBalance);
		}
	}

	private async Task<decimal> GetCarryInAsync(Guid employeeId, Guid academicYearId, Guid ruleId)
	{
		var carryInByRule = await _carryForwardBalanceReader.GetCarryInByRuleAsync(
			employeeId,
			academicYearId,
			new[] { ruleId });
		return carryInByRule.GetValueOrDefault(ruleId);
	}
}
