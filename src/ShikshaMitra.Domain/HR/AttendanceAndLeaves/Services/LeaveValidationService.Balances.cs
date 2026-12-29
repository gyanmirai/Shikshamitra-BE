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

		var policy = await _leavePolicyRepository.GetWithRulesAsync(rule.LeavePolicyId);
		if (policy == null)
		{
			return 0;
		}

		var settlement = await PaidSettlementAsync(employeeId, policy.AcademicYearId, rule.PaidType);
		if (settlement.IsClosed) return 0m;
		if (rule.IsUnlimited) return decimal.MaxValue;

		var approvedDays = await _leaveBalanceUnitService.GetApprovedUsedByYearAndPaidTypeAsync(
			employeeId, policy.AcademicYearId, rule.PaidType);
		var academicYear = await _academicYearRepository.GetAsync(policy.AcademicYearId);
		var employee = await _employeeRepository.GetAsync(employeeId);
		var accrued = LeaveAccrualCalculator.CalculateAccruedDays(
			policy,
			rule,
			academicYear.StartDate,
			academicYear.EndDate,
			employee.DateOfJoining,
			(await _schoolClock.ReadAsync()).LocalDate);
		var carryIn = settlement.CarryIn;

		return (accrued ?? 0m) + carryIn - approvedDays;
	}

	public async Task EnsureSufficientLeaveBalanceAsync(
		Guid employeeId,
		LeavePolicy policy,
		LeavePolicyRule rule,
		decimal requestedUnits,
		DateTime evaluationDate)
	{
		var settlement = await PaidSettlementAsync(employeeId, policy.AcademicYearId, rule.PaidType);
		if (settlement.IsClosed)
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementAlreadyFinalized);

		if (rule.IsUnlimited || rule.AllowNegativeBalance)
		{
			return;
		}

		var approvedDays = await _leaveBalanceUnitService.GetApprovedUsedByYearAndPaidTypeAsync(
			employeeId,
			policy.AcademicYearId,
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
		var carryIn = settlement.CarryIn;
		var remainingBalance = (accrued ?? 0m) + carryIn - approvedDays;
		if (requestedUnits > remainingBalance)
		{
			throw new BusinessException(HRErrorCodes.LeaveInsufficientBalance);
		}
	}

	public async Task EnsureCancellationAllowedAsync(EmployeeLeave leave)
	{
		if (await IsPaidYearSettledAsync(leave))
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementAlreadyFinalized);
	}

	public async Task<bool> IsPaidYearSettledAsync(EmployeeLeave leave)
	{
		if ((leave.ApprovedPaidType ?? leave.PaidType) != LeavePaidType.Paid) return false;

		var policy = await _leavePolicyRepository.GetAsync(leave.LeavePolicyId);
		return (await _carryForwardBalanceReader.GetPaidSettlementAsync(leave.EmployeeId, policy.AcademicYearId)).IsClosed;
	}

	private Task<AnnualPaidSettlement> PaidSettlementAsync(Guid employeeId, Guid academicYearId, LeavePaidType type) =>
		type == LeavePaidType.Paid
			? _carryForwardBalanceReader.GetPaidSettlementAsync(employeeId, academicYearId)
			: Task.FromResult(default(AnnualPaidSettlement));
}
