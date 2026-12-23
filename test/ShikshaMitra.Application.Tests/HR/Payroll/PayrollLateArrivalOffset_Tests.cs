using ShikshaMitra.HR.WorkShifts;
using System;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.TenantSettings;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class PayrollLateArrivalOffset_Tests
{
	[Theory]
	[InlineData(5, false)]
	[InlineData(6, true)]
	public void Ordinary_monthly_deductions_use_the_same_school_clock_as_attendance(int minute, bool expectedLate)
	{
		var day = new DateOnly(2026, 6, 12);
		var arrival = new TimeOnly(9, minute);
		var instant = new DateTimeOffset(day.ToDateTime(arrival), TimeSpan.FromHours(5.5)).ToUniversalTime();
		var shift = new EmployeeShiftAssignment(Guid.NewGuid(), Guid.NewGuid(),
			new EmployeeWorkShift(Guid.NewGuid(), Guid.NewGuid(), "Office", new(9, 0), new(17, 0)), day);
		var attendance = new EmployeeAttendance
		{
			AttendanceDate = day, TimeIn = instant, SchoolLocalTimeIn = arrival, ResolvedPunchInUtc = instant
		};
		PayrollLateArrivalDeductionCalculator.IsLateArrival(attendance, new EmployeeWorkSchedule([shift]), 5).ShouldBe(expectedLate);
	}

	[Theory]
	[InlineData(8, 59, false)]
	[InlineData(9, 5, false)]
	[InlineData(9, 6, true)]
	public void Approved_half_late_history_and_monthly_deduction_use_signed_school_clock_difference(
		int hour, int minute, bool expectedLate)
	{
		var day = new DateOnly(2026, 6, 12);
		var start = new TimeOnly(9, 0);
		var arrival = new TimeOnly(hour, minute);
		var ending = new TimeOnly(13, 0);
		var shift = new EmployeeShiftAssignment(Guid.NewGuid(), Guid.NewGuid(),
			new EmployeeWorkShift(Guid.NewGuid(), Guid.NewGuid(), "Office", start, new TimeOnly(17, 0)), day);
		var offset = TimeSpan.FromHours(5.5);
		var attendance = new EmployeeAttendance
		{
			AttendanceDate = day, AcceptedHalfDayLeaveId = Guid.NewGuid(), AcceptedExpectedWorkStart = start,
			AcceptedHalfDayCaptureMode = AcceptedHalfDayCaptureMode.Timed,
			SchoolLocalTimeIn = arrival, SchoolLocalTimeOut = ending,
			ResolvedPunchInUtc = new DateTimeOffset(day.ToDateTime(arrival), offset).ToUniversalTime(),
			ResolvedPunchOutUtc = new DateTimeOffset(day.ToDateTime(ending), offset).ToUniversalTime()
		};
		AttendancePolicyLateArrivalEvaluator.ExceedsGrace(arrival, start, 5).ShouldBe(expectedLate);
		PayrollLateArrivalDeductionCalculator.IsLateArrival(attendance, new EmployeeWorkSchedule([shift]), 5).ShouldBe(expectedLate);
	}

	[Theory]
	[InlineData(0, 30, false)]
	[InlineData(330, 30, false)]
	[InlineData(-300, 30, false)]
	[InlineData(0, 31, true)]
	[InlineData(330, 31, true)]
	[InlineData(-300, 31, true)]
	public void Legacy_attendance_uses_the_stored_UTC_clock_regardless_of_reader_offset(
		int offsetMinutes, int minute, bool expectedLate)
	{
		var day = new DateOnly(2026, 6, 12);
		var shift = new EmployeeShiftAssignment(Guid.NewGuid(), Guid.NewGuid(),
			new EmployeeWorkShift(Guid.NewGuid(), Guid.NewGuid(), "Office", new(9, 0), new(17, 0)), day);
		// Legacy rows stored the entered clock at zero offset, even when read through a different local offset.
		var timeIn = new DateTimeOffset(2026, 6, 12, 9, minute, 0, TimeSpan.Zero)
			.ToOffset(TimeSpan.FromMinutes(offsetMinutes));
		var attendance = new EmployeeAttendance { AttendanceDate = day, TimeIn = timeIn };
		PayrollLateArrivalDeductionCalculator.IsLateArrival(attendance, new EmployeeWorkSchedule([shift]), 30).ShouldBe(expectedLate);
	}
}
