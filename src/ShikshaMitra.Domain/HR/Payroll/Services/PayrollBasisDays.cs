using System;
using System.Collections.Generic;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.Settings;

namespace ShikshaMitra.HR.Payroll.Services;

public static class PayrollBasisDays
{
	public static PayrollBasisDaysResult ResolvePolicy(
		PayrollPolicy policy,
		int year,
		int month,
		decimal workingWeekdaysMinusHolidayWeekdays,
		IReadOnlyDictionary<DateOnly, decimal>? workingUnitsByDate = null)
	{
		// A month with no working day at all, such as a full summer vacation, still pays the monthly
		// salary. Calendar days keep that payable and prorate staff who join or leave during it.
		var mode = policy.DayCalculationType == DayCalculationType.WorkingDays && workingWeekdaysMinusHolidayWeekdays <= 0m
			? DayCalculationType.TotalMonthDays
			: policy.DayCalculationType;
		return mode switch
		{
			DayCalculationType.WorkingDays => new PayrollBasisDaysResult(
				workingWeekdaysMinusHolidayWeekdays,
				DayCalculationType.WorkingDays,
				UsedTenantDefault: false,
				policy.SaturdayWorkPolicy,
				workingUnitsByDate),

			DayCalculationType.TotalMonthDays => new PayrollBasisDaysResult(
				DateTime.DaysInMonth(year, month),
				DayCalculationType.TotalMonthDays,
				UsedTenantDefault: false,
				policy.SaturdayWorkPolicy,
				workingUnitsByDate),

			DayCalculationType.ManualDays => new PayrollBasisDaysResult(
				policy.GetManualDaysForMonth(year, month)
					?? throw new InvalidOperationException($"ManualDays must be set for {year}-{month:00} when mode is ManualDays."),
				DayCalculationType.ManualDays,
				UsedTenantDefault: false,
				policy.SaturdayWorkPolicy,
				workingUnitsByDate),

			_ => throw new ArgumentOutOfRangeException(nameof(policy), policy.DayCalculationType, "Unknown day calculation type.")
		};
	}
}
