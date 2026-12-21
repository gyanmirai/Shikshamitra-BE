using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

internal sealed record PayrollRunItemPreview(
	PayrollAttendancePayableDays AttendanceSummary,
	PayrollComputationResult Computation,
	decimal? NetPayDelta,
	decimal? NetPayDeltaPercent,
	bool HasAttendanceEvidence)
{
	public static PayrollRunItemPreview Prepare(
		List<EmployeeAttendance> attendanceRecords,
		List<EmployeePayrollComponent> components,
		List<PayrollAdjustment> adjustments,
		PayrollBasisDaysResult basis,
		int year,
		int month,
		IReadOnlyList<Holiday> holidays,
		IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>? leaveUnitsByDate,
		decimal? previousMonthNetPay,
		DateOnly? employmentStartDate,
		EmployeeWorkSchedule? shift = null,
		AttendancePolicy? attendancePolicy = null,
		PayrollStatutoryRuleSet? statutoryRules = null,
		decimal? protectedMonthlyCost = null,
		FrozenAttendancePolicy? frozen = null)
	{
		var attendanceSummary = PayrollAttendanceCalculator.CalculatePayableDays(
			attendanceRecords,
			basis,
			year,
			month,
			holidays,
			leaveUnitsByDate,
			employmentStartDate);
		var allComponents = components
			.Concat(adjustments.Select(PayrollRunProjection.ToPayrollComponent))
			.ToList();
		var overtimeComponent = BuildOvertimeComponent(
			attendanceRecords,
			allComponents,
			basis,
			year,
			month,
			employmentStartDate,
			shift,
			attendancePolicy, frozen);
		if (overtimeComponent != null)
		{
			allComponents.Add(overtimeComponent);
			if (statutoryRules?.EmployeeStateInsurance is { } esi)
				statutoryRules = statutoryRules with
				{
					EmployeeStateInsurance = esi with { SystemOvertimeComponentId = overtimeComponent.Id }
				};
		}

		var computation = !protectedMonthlyCost.HasValue ? PayrollComputation.Calculate(
			attendanceSummary.PresentDays,
			attendanceSummary.HalfWorkingDays,
			attendanceSummary.PayableDays,
			basis.BasisDays,
			allComponents,
			statutoryRules) : PayrollSalaryProtection.Calculate(
			attendanceSummary.PresentDays, attendanceSummary.HalfWorkingDays, attendanceSummary.PayableDays,
			basis.BasisDays, allComponents, statutoryRules, protectedMonthlyCost.Value);
		var netPayDelta = previousMonthNetPay.HasValue
			? computation.NetPay - previousMonthNetPay.Value
			: (decimal?) null;
		var netPayDeltaPercent = previousMonthNetPay.HasValue && previousMonthNetPay.Value != 0
			? netPayDelta / previousMonthNetPay.Value * 100m
			: (decimal?) null;
		var hasAttendanceEvidence = PayrollIssueCodeBuilder.HasAttendanceEvidence(
			attendanceRecords,
			leaveUnitsByDate,
			employmentStartDate,
			year,
			month);

		return new PayrollRunItemPreview(
			attendanceSummary,
			computation,
			netPayDelta,
			netPayDeltaPercent,
			hasAttendanceEvidence);
	}

	private static EmployeePayrollComponent? BuildOvertimeComponent(
		IReadOnlyList<EmployeeAttendance> attendanceRecords,
		IReadOnlyList<EmployeePayrollComponent> components,
		PayrollBasisDaysResult basis,
		int year,
		int month,
		DateOnly? employmentStartDate,
		EmployeeWorkSchedule? shift,
		AttendancePolicy? attendancePolicy, FrozenAttendancePolicy? frozen)
	{
		var enabled = frozen?.OvertimeEnabled ?? attendancePolicy?.OvertimeEnabled ?? false;
		var rate = frozen is null ? attendancePolicy?.OvertimeRate : frozen.OvertimeRate;
		var minimum = frozen is null ? attendancePolicy?.MinOvertimeMinutes : frozen.MinimumOvertimeMinutes;
		if (shift == null ||
			!enabled || rate == AttendanceOvertimeRate.Flat || !minimum.HasValue ||
			basis.BasisDays <= 0m)
		{
			return null;
		}

		var eligible = attendanceRecords.Where(x => x.AttendanceDate.Year == year && x.AttendanceDate.Month == month && (!employmentStartDate.HasValue || x.AttendanceDate >= employmentStartDate) && x.StatusType == EmployeeAttendanceStatusType.Present && x.TimeIn.HasValue && x.TimeOut.HasValue).GroupBy(x => x.AttendanceDate).Select(x => x.Last()).ToList();
		var fullGrossSalary = components.Where(c => c.IsEarning && !c.IsTemp).Sum(c => c.Amount);
		var multiplier = rate == AttendanceOvertimeRate.OnePointFiveX ? 1.5m : rate == AttendanceOvertimeRate.TwoX ? 2m : 0m;
		decimal overtimeMinutes = 0, weightedDays = 0;
		foreach (var day in eligible)
		{
			var effective = shift.Require(day.AttendanceDate);
			var duration = (decimal) (effective.EndTime - effective.StartTime).TotalMinutes;
			var minutes = CalculateOvertimeMinutes([day], year, month, employmentStartDate, effective.EndTime);
			overtimeMinutes += minutes; weightedDays += minutes / duration;
		}
		if (overtimeMinutes < minimum.Value) return null;
		var amount = Math.Round(fullGrossSalary / basis.BasisDays * weightedDays * multiplier, 2, MidpointRounding.AwayFromZero);
		if (amount <= 0m)
		{
			return null;
		}

		return new EmployeePayrollComponent(
			attendancePolicy.Id,
			components.FirstOrDefault()?.EmployeeId ?? Guid.Empty,
			"Overtime Pay",
			componentId: null,
			description: $"{overtimeMinutes:0.##} overtime minutes",
			amount,
			isFixed: true,
			isTemp: true,
			applicableMonth: new DateTime(year, month, 1),
			SalaryComponentType.Fixed,
			SalaryComponentDependency.None,
			isEarning: true,
			usesMasterValue: false);
	}

	private static decimal CalculateOvertimeMinutes(
		IReadOnlyList<EmployeeAttendance> attendanceRecords,
		int year,
		int month,
		DateOnly? employmentStartDate,
		TimeOnly shiftEndTime)
	{
		var monthStartDate = DateOnly.FromDateTime(new DateTime(year, month, 1));
		var endDate = DateOnly.FromDateTime(new DateTime(year, month, DateTime.DaysInMonth(year, month)));
		var startDate = employmentStartDate.HasValue && employmentStartDate.Value > monthStartDate
			? employmentStartDate.Value
			: monthStartDate;

		return attendanceRecords
			.Where(a =>
				a.AttendanceDate >= startDate &&
				a.AttendanceDate <= endDate &&
				a.StatusType == EmployeeAttendanceStatusType.Present &&
				a.TimeIn.HasValue &&
				a.TimeOut.HasValue)
			.GroupBy(a => a.AttendanceDate)
			.Select(g => g.Last())
			.Sum(a =>
			{
				var timeOut = a.TimeOut!.Value;
				var utcTimeOut = timeOut.UtcDateTime;
				var utcTimeOutDate = DateOnly.FromDateTime(utcTimeOut);
				var dayOffset = utcTimeOutDate.DayNumber - a.AttendanceDate.DayNumber;
				var minutesAfterShiftEnd =
					dayOffset * 24m * 60m +
					(decimal) (utcTimeOut.TimeOfDay - shiftEndTime.ToTimeSpan()).TotalMinutes;
				return Math.Max(0m, minutesAfterShiftEnd);
			});
	}
}
