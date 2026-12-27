using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Services;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollSnapshotAttendanceAdjustments(
	PayrollApprovedLeaveResolver payrollApprovedLeaveResolver,
	PayrollLateArrivalDeductionAdjustmentService lateArrivalDeductionAdjustmentService,
	PayrollAdjustmentReader adjustmentReader) : ITransientDependency
{
	internal Task<Dictionary<Guid, IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>>> ResolveLeaveAsync(
		List<Employee> employees, int year, int month, PayrollComputationInputs inputs,
		Dictionary<Guid, PayrollEmployeeComputationContext> contexts, PayrollCorrectionInputs? correction) =>
		correction is null
			? ResolveApprovedLeaveAsync(employees, year, month, contexts)
			: ResolveCorrectionLeaveAsync(correction.EmployeeId, inputs.AttendanceByEmployee[correction.EmployeeId],
				employees, year, month, contexts, correction.Frozen);

	private async Task<Dictionary<Guid, IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>>> ResolveApprovedLeaveAsync(
		List<Employee> scopedEmployees, int year, int month,
		IReadOnlyDictionary<Guid, PayrollEmployeeComputationContext> payrollContextByEmployee)
	{
		var payrollReadyEmployeeIds = payrollContextByEmployee.Keys.ToList();
		var leaveUnitsByEmployee = await payrollApprovedLeaveResolver.ResolveLeaveUnitsByEmployeeAsync(
			payrollReadyEmployeeIds,
			year,
			month,
			payrollContextByEmployee.ToDictionary(
				x => x.Key,
				x => (IReadOnlyDictionary<DateOnly, decimal>) x.Value.WorkingUnitsByDate));
		foreach (var employee in scopedEmployees)
		{
			if (leaveUnitsByEmployee.TryGetValue(employee.Id, out var leaveUnits))
				leaveUnitsByEmployee[employee.Id] = leaveUnits.Where(day => EmployeeLifecycleEligibility.IsAttendanceEligibleOnDate(
					employee.EmployeeStatusType, employee.StatusEffectiveDate, employee.StatusLastChangedAt, day.Key))
					.ToDictionary(day => day.Key, day => day.Value);
		}
		return leaveUnitsByEmployee;
	}

	private async Task<Dictionary<Guid, IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>>> ResolveCorrectionLeaveAsync(
		Guid employeeId, List<EmployeeAttendance> attendance, List<Employee> scopedEmployees, int year, int month,
		Dictionary<Guid, PayrollEmployeeComputationContext> payrollContextByEmployee, FrozenCorrectionCalculation? frozen)
	{
		var leave = frozen is null ? await ResolveApprovedLeaveAsync(scopedEmployees, year, month, payrollContextByEmployee) : new()
		{
			[employeeId] = frozen.Basis.Days.Where(day => day.EmploymentEligible && day.LeaveUnits is not null)
				.ToDictionary(day => day.Date, day => day.LeaveUnits!)
		};
		if (leave.TryGetValue(employeeId, out var recorded))
			leave[employeeId] = await payrollApprovedLeaveResolver.ExcludeReturnedDaysAsync(employeeId, recorded,
				attendance.Select(day => day.AttendanceDate).ToHashSet());
		return leave;
	}

	internal async Task<IReadOnlyDictionary<Guid, List<PayrollAdjustment>>> ResolveLateArrivalAdjustmentsAsync(
		string internalMonthYear, int year, int month, List<Employee> scopedEmployees, PayrollComputationInputs inputs,
		IReadOnlyDictionary<Guid, PayrollEmployeeComputationContext> payrollContextByEmployee, PayrollCorrectionInputs? correction)
	{
		if (correction is null)
		{
			var changed = await lateArrivalDeductionAdjustmentService.SyncAsync(
				internalMonthYear,
				year,
				month,
				scopedEmployees,
				inputs.AttendanceByEmployee,
				inputs.ShiftsById,
				payrollContextByEmployee.ToDictionary(x => x.Key, x => x.Value.ResolvedPolicies));
			if (changed.Count == 0) return inputs.AdjustmentsByEmployee;
			var refreshed = await adjustmentReader.GetByEmployeeAsync(internalMonthYear, changed);
			var updated = new Dictionary<Guid, List<PayrollAdjustment>>(inputs.AdjustmentsByEmployee);
			foreach (var id in changed)
				updated[id] = refreshed.GetValueOrDefault(id) ?? [];
			return updated;
		}

		// Recalculate this derived adjustment in memory. A correction draft must not write attendance penalties.
		var employee = scopedEmployees.Single();
		var adjustments = inputs.AdjustmentsByEmployee.GetValueOrDefault(employee.Id)?.ToList() ?? [];
		var previous = adjustments.FirstOrDefault(x => x.SourceType == PayrollAdjustmentSourceTypes.LateArrivalSalaryDeduction);
		adjustments.RemoveAll(x => x.SourceType == PayrollAdjustmentSourceTypes.LateArrivalSalaryDeduction);
		if (payrollContextByEmployee.TryGetValue(employee.Id, out var context))
		{
			var desired = correction.Frozen is null
				? PayrollLateArrivalDeductionCalculator.Calculate(internalMonthYear, year, month, employee,
					inputs.AttendanceByEmployee[employee.Id], inputs.ShiftsById.GetValueOrDefault(employee.Id), context.ResolvedPolicies.AttendancePolicy)
				: CalculateFrozenDeduction(correction.Frozen, employee.Id, internalMonthYear, context.Basis.EmploymentEndDate);
			if (desired != null) adjustments.Add(new PayrollAdjustment(previous?.Id ?? desired.SourceId, employee.TenantId,
				internalMonthYear, employee.Id, PayrollLateArrivalDeductionCalculator.AdjustmentName, desired.Amount, false,
				PayrollLateArrivalDeductionCalculator.AdjustmentReason, desired.Description,
				PayrollAdjustmentSourceTypes.LateArrivalSalaryDeduction, desired.SourceId, true));
		}
		return new Dictionary<Guid, List<PayrollAdjustment>> { [employee.Id] = adjustments };
	}

	private static PayrollLateArrivalDeductionCalculation? CalculateFrozenDeduction(FrozenCorrectionCalculation frozen,
		Guid employeeId, string month, DateOnly? lastDay)
	{
		var policy = frozen.Basis.MonthlyPolicy;
		if (policy.Penalty != AttendancePenaltyType.SalaryDeduction || policy.PenaltyDeduction is not > 0m) return null;
		var dates = frozen.Candidate.Results.Where(day => day.MonthlyLate && (lastDay is null || day.Date <= lastDay)).Select(day => day.Date).ToList();
		return PayrollLateArrivalDeductionCalculator.CalculateFromDates(month, employeeId, dates,
			policy.PenaltyDeduction.Value, policy.AllowedLate, policy.PenaltyThreshold);
	}
}
