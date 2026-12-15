using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Settings;

namespace ShikshaMitra.HR.Payroll.Services;

public static partial class PayrollAttendanceCalculator
{
	private static decimal ApplyApprovedLeaveUnits(
		decimal payableDays,
		Dictionary<DateOnly, decimal> payableByDate,
		IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>? leaveUnitsByDate,
		DateOnly startDate,
		DateOnly endDate,
		PayrollBasisDaysResult basis,
		IReadOnlyDictionary<DateOnly, decimal> workingUnitsByDate)
	{
		if (leaveUnitsByDate is not { Count: > 0 })
		{
			return payableDays;
		}

		foreach (var (date, leaveUnits) in leaveUnitsByDate)
		{
			if (date < startDate || date > endDate)
			{
				continue;
			}

			if (basis.EffectiveMode == DayCalculationType.WorkingDays && !IsWorkingDay(date, workingUnitsByDate))
			{
				continue;
			}

			var maxUnitsForDate = basis.EffectiveMode == DayCalculationType.WorkingDays
				? GetWorkingUnit(date, workingUnitsByDate)
				: 1m;
			var currentUnits = payableByDate.GetValueOrDefault(date);
			var resolvedUnits = ResolvePayableUnitsWithApprovedLeave(currentUnits, leaveUnits, maxUnitsForDate);
			if (resolvedUnits == currentUnits)
			{
				continue;
			}

			payableDays += resolvedUnits - currentUnits;
			payableByDate[date] = resolvedUnits;
		}

		return payableDays;
	}

	private static decimal ResolvePayableUnitsWithApprovedLeave(
		decimal currentUnits,
		PayrollLeaveUnits leaveUnits,
		decimal maxUnitsForDate)
	{
		maxUnitsForDate = Math.Max(0m, maxUnitsForDate);
		currentUnits = Math.Clamp(currentUnits, 0m, maxUnitsForDate);
		var paidUnitsForDate = Math.Clamp(leaveUnits.PaidUnits, 0m, maxUnitsForDate);
		var unpaidUnitsForDate = Math.Clamp(leaveUnits.UnpaidUnits, 0m, maxUnitsForDate);
		var attendanceCapacityAfterUnpaidLeave = Math.Max(0m, maxUnitsForDate - unpaidUnitsForDate);
		return Math.Clamp(Math.Min(attendanceCapacityAfterUnpaidLeave, currentUnits + paidUnitsForDate), 0m, maxUnitsForDate);
	}
}
