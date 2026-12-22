using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

internal static class PayrollLateArrivalDeductionCalculator
{
	public const string AdjustmentName = "Late arrival deduction";
	public const string AdjustmentReason = "Attendance policy late-arrival salary deduction";

	public static PayrollLateArrivalDeductionCalculation? Calculate(
		string internalMonthYear,
		int year,
		int month,
		Employee employee,
		IReadOnlyCollection<EmployeeAttendance> attendanceRecords,
		EmployeeWorkSchedule? shift,
		AttendancePolicy policy)
	{
		if (policy.PenaltyType != AttendancePenaltyType.SalaryDeduction ||
			!policy.PenaltyDeductionAmount.HasValue ||
			policy.PenaltyDeductionAmount.Value <= 0m ||
			shift == null)
		{
			return null;
		}

		var lateDates = attendanceRecords
			.Where(x =>
				x.AttendanceDate.Year == year &&
				x.AttendanceDate.Month == month &&
				IsLateArrival(x, shift, policy.GraceTime))
			.OrderBy(x => x.AttendanceDate)
			.Select(x => x.AttendanceDate)
			.ToList();
		return CalculateFromDates(internalMonthYear, employee.Id, lateDates, policy.PenaltyDeductionAmount.Value,
			policy.MaxLateAllowedPerMonth, policy.PenaltyCountThreshold);
	}

	internal static PayrollLateArrivalDeductionCalculation? CalculateFromDates(string month, Guid employeeId,
		IReadOnlyList<DateOnly> lateDates, decimal deductionAmount, int allowed, int threshold)
	{
		var effectiveTrigger = Math.Max(allowed + 1, Math.Max(1, threshold));
		var chargedCount = Math.Max(0, lateDates.Count - effectiveTrigger + 1);
		if (chargedCount == 0)
		{
			return null;
		}

		var amountPerLate = Math.Round(
			deductionAmount,
			2,
			MidpointRounding.AwayFromZero);
		var amount = Math.Round(chargedCount * amountPerLate, 2, MidpointRounding.AwayFromZero);
		if (amount <= 0m)
		{
			return null;
		}

		var chargedDates = lateDates
			.Skip(Math.Max(0, effectiveTrigger - 1))
			.Select(x => x.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
		var description = string.Format(
			CultureInfo.InvariantCulture,
			"{0} late arrival(s) charged at {1:0.##} each. Dates: {2}.",
			chargedCount,
			amountPerLate,
			string.Join(", ", chargedDates));

		return new PayrollLateArrivalDeductionCalculation(
			employeeId,
			amount,
			description,
			CreateSourceId(month, employeeId));
	}

	internal static bool IsLateArrival(DateTimeOffset timeIn, EmployeeShiftAssignment shift, int graceTime) =>
		// Attendance's HH:mm contract stores clock values at offset zero. Npgsql's legacy reader
		// can return the same instant in the server's local offset; that must not add a late penalty.
		(timeIn.UtcDateTime.TimeOfDay - shift.StartTime.ToTimeSpan()).TotalMinutes > graceTime;

	internal static bool IsLateArrival(EmployeeAttendance row, EmployeeWorkSchedule shift, int graceTime)
	{
		if (row.AcceptedHalfDayLeaveId.HasValue || row.AcceptedHalfDayCaptureMode.HasValue)
			return row.AcceptedHalfDayCaptureMode == AcceptedHalfDayCaptureMode.Timed &&
				row.SchoolLocalTimeIn is TimeOnly arrival && row.SchoolLocalTimeOut is TimeOnly departure &&
				row.ResolvedPunchInUtc is DateTimeOffset instant && row.ResolvedPunchOutUtc > instant && departure > arrival &&
				row.AcceptedExpectedWorkStart is TimeOnly start && AttendancePolicyLateArrivalEvaluator.ExceedsGrace(arrival, start, graceTime);
		return AttendancePolicyLateArrivalEvaluator.ArrivalClock(row.SchoolLocalTimeIn, row.TimeIn) is TimeOnly clock &&
			AttendancePolicyLateArrivalEvaluator.ExceedsGrace(clock, shift.Require(row.AttendanceDate).StartTime, graceTime);
	}

	private static Guid CreateSourceId(string internalMonthYear, Guid employeeId)
	{
		var hash = SHA256.HashData(Encoding.UTF8.GetBytes(
			$"{PayrollAdjustmentSourceTypes.LateArrivalSalaryDeduction}|{internalMonthYear}|{employeeId:D}"));
		return new Guid(hash.Take(16).ToArray());
	}
}

internal sealed record PayrollLateArrivalDeductionCalculation(
	Guid EmployeeId,
	decimal Amount,
	string Description,
	Guid SourceId);
