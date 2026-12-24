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
	public static decimal GetPayableUnitsForStatus(
		EmployeeAttendanceStatusType status,
		decimal maxUnits) => status switch
	{
		EmployeeAttendanceStatusType.Present => maxUnits,
		EmployeeAttendanceStatusType.HalfDayLeave => maxUnits * 0.5m,
		_ => 0m
	};

	public static PayrollAttendancePayableDays CalculatePayableDays(
		IReadOnlyList<PayrollApprovedAttendanceDay> approvedDays,
		PayrollBasisDaysResult basis,
		int year,
		int month,
		IReadOnlyList<Holiday> holidays,
		IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>? leaveUnitsByDate = null,
		DateOnly? employmentStartDate = null)
	{
		var monthStartDate = DateOnly.FromDateTime(new DateTime(year, month, 1));
		var endDate = DateOnly.FromDateTime(new DateTime(year, month, DateTime.DaysInMonth(year, month)));
		if (basis.EmploymentEndDate is { } exit && exit < endDate) endDate = exit;
		var startDate = employmentStartDate.HasValue && employmentStartDate.Value > monthStartDate
			? employmentStartDate.Value
			: monthStartDate;
		var monthRecords = approvedDays
			.Where(a => a.Date >= startDate && a.Date <= endDate)
			.GroupBy(a => a.Date)
			.Select(g => g.Last())
			.ToList();

		var workingUnitsByDate = basis.WorkingUnitsByDate
			?? PayrollMonthCalendar.BuildWorkingUnitsByDate(
				year,
				month,
				holidays,
				basis.SaturdayWorkPolicy,
				Array.Empty<PayrollHolidayOverride>());

		if (basis.EffectiveMode == DayCalculationType.WorkingDays)
		{
			monthRecords = monthRecords.Where(a => IsWorkingDay(a.Date, workingUnitsByDate)).ToList();
		}

		var present = monthRecords.Count(a => a.Status == EmployeeAttendanceStatusType.Present);
		var half = monthRecords.Count(a => a.Status == EmployeeAttendanceStatusType.HalfDayLeave);
		var payableByDate = monthRecords.ToDictionary(
			a => a.Date,
			a =>
			{
				var maxUnits = GetWorkingUnit(a.Date, workingUnitsByDate);
				return Math.Clamp(a.PayableUnits, 0m, maxUnits);
			});

		return CompleteMonth(present, half, payableByDate,
			leaveUnitsByDate,
			startDate,
			endDate,
			basis,
			workingUnitsByDate);
	}

	public static PayrollAttendancePayableDays CalculatePayableDays(
		IReadOnlyList<EmployeeAttendance> attendanceRecords,
		PayrollBasisDaysResult basis,
		int year,
		int month,
		IReadOnlyList<Holiday> holidays,
		IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>? leaveUnitsByDate = null,
		DateOnly? employmentStartDate = null)
	{
		var monthStartDate = DateOnly.FromDateTime(new DateTime(year, month, 1));
		var endDate = DateOnly.FromDateTime(new DateTime(year, month, DateTime.DaysInMonth(year, month)));
		if (basis.EmploymentEndDate is { } exit && exit < endDate) endDate = exit;
		var startDate = employmentStartDate.HasValue && employmentStartDate.Value > monthStartDate
			? employmentStartDate.Value
			: monthStartDate;
		var monthRecords = attendanceRecords
			.Where(a => a.AttendanceDate >= startDate && a.AttendanceDate <= endDate)
			.GroupBy(a => a.AttendanceDate)
			.Select(g => g.Last())
			.ToList();

		var workingUnitsByDate = basis.WorkingUnitsByDate
			?? PayrollMonthCalendar.BuildWorkingUnitsByDate(
				year,
				month,
				holidays,
				basis.SaturdayWorkPolicy,
				Array.Empty<PayrollHolidayOverride>());
		if (basis.EffectiveMode == DayCalculationType.WorkingDays)
		{
			monthRecords = monthRecords
				.Where(a => IsWorkingDay(a.AttendanceDate, workingUnitsByDate))
				.ToList();
		}

		var present = monthRecords.Count(a => a.StatusType == EmployeeAttendanceStatusType.Present);
		var half = monthRecords.Count(a => a.StatusType == EmployeeAttendanceStatusType.HalfDayLeave);
		var attendancePayableByDate = monthRecords.ToDictionary(
			a => a.AttendanceDate,
			a =>
			{
				var dayUnit = GetWorkingUnit(a.AttendanceDate, workingUnitsByDate);

				return GetPayableUnitsForStatus(a.StatusType, dayUnit);
			});

		return CompleteMonth(present, half, attendancePayableByDate,
			leaveUnitsByDate,
			startDate,
			endDate,
			basis,
			workingUnitsByDate);
	}

	private static PayrollAttendancePayableDays CompleteMonth(
		int present, int half, Dictionary<DateOnly, decimal> payableByDate,
		IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>? leaveUnitsByDate,
		DateOnly startDate, DateOnly endDate, PayrollBasisDaysResult basis,
		IReadOnlyDictionary<DateOnly, decimal> workingUnitsByDate)
	{
		// Check the source marks before applying leave. A half-day approval alone
		// cannot account for the other half of a scheduled full day.
		var missing = new List<DateOnly>();
		foreach (var (date, scheduled) in workingUnitsByDate)
		{
			if (scheduled <= 0 || date < startDate || date > endDate || payableByDate.ContainsKey(date)) continue;
			var leave = leaveUnitsByDate?.GetValueOrDefault(date);
			if (leave is null || leave.PaidUnits + leave.UnpaidUnits < scheduled) missing.Add(date);
		}

		var payable = ApplyApprovedLeaveUnits(payableByDate.Values.Sum(), payableByDate,
			leaveUnitsByDate, startDate, endDate, workingUnitsByDate);
		if (missing.Count == 0 && basis.EffectiveMode != DayCalculationType.WorkingDays)
		{
			// Subtract only scheduled shortfalls. A punch on a paid rest day
			// cannot compensate for an absence or create extra base salary.
			var scheduledDays = workingUnitsByDate
				.Where(x => x.Key >= startDate && x.Key <= endDate && x.Value > 0).ToList();
			var shortfall = scheduledDays.Sum(x => Math.Max(0m, x.Value - payableByDate.GetValueOrDefault(x.Key)));
			var monthLength = DateTime.DaysInMonth(endDate.Year, endDate.Month);
			var eligibleDays = Math.Max(0, endDate.DayNumber - startDate.DayNumber + 1);
			var fullyUnpaid = scheduledDays.Count > 0 && scheduledDays.All(day =>
				payableByDate.GetValueOrDefault(day.Key) <= 0m);
			payable = fullyUnpaid ? 0m : basis.BasisDays * eligibleDays / monthLength - shortfall;
		}

		return new PayrollAttendancePayableDays(present, half, Math.Max(0m, payable)) { MissingDates = missing };
	}

	private static bool IsWorkingDay(DateOnly date, IReadOnlyDictionary<DateOnly, decimal> workingUnitsByDate) =>
		GetWorkingUnit(date, workingUnitsByDate) > 0m;

	private static decimal GetWorkingUnit(DateOnly date, IReadOnlyDictionary<DateOnly, decimal> workingUnitsByDate) =>
		workingUnitsByDate.TryGetValue(date, out var unit) ? unit : 0m;
}
