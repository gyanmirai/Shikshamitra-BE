using System;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.WorkShifts;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceRegisterTimingCalculator_Tests
{
	[Theory]
	[InlineData("Etc/UTC", false, "attendanceTimeZoneConflict")]
	[InlineData(null, false, "attendanceTimeZoneUnavailable")]
	[InlineData("Invalid/Zone", false, "attendanceTimeZoneUnavailable")]
	[InlineData("Etc/UTC", true, "noScheduledWork")]
	public void Required_zone_problem_preserves_observed_evidence_and_marks_coverage_for_review(
		string? attendanceZone, bool noWork, string reason)
	{
		var date = new DateOnly(2026, 4, 17);
		var day = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
		var tenantId = Guid.NewGuid();
		var employeeId = Guid.NewGuid();
		var leaveId = Guid.NewGuid();
		var start = new TimeOnly(7, 0);
		var midpoint = new TimeOnly(9, 30);
		var end = new TimeOnly(12, 0);
		var shift = new EmployeeWorkShift(Guid.NewGuid(), tenantId, "Synthetic shift", start, end);
		var assignment = new EmployeeShiftAssignment(Guid.NewGuid(), employeeId, shift, date);
		var row = new RegisterProjection
		{
			EmployeeId = employeeId,
			AttendanceDate = date,
			Attendance = new EmployeeAttendance
			{
				AcceptedSchoolTimeZoneId = attendanceZone,
				AcceptedHalfDayLeaveId = leaveId,
				AcceptedExpectedWorkStart = midpoint,
				AcceptedExpectedWorkEnd = end,
				AcceptedHalfDayCaptureMode = AcceptedHalfDayCaptureMode.Timed,
				AcceptedHalfDayOutcome = ApprovedHalfDayAttendanceOutcome.Worked,
				SchoolLocalTimeIn = midpoint,
				SchoolLocalTimeOut = end,
				ResolvedPunchInUtc = day.AddHours(4),
				ResolvedPunchOutUtc = day.AddHours(6.5)
			}
		};
		var leave = new ApprovedAttendanceLeaveRow(leaveId, employeeId, true, day, day, true, "Asia/Kolkata",
			start, midpoint, midpoint, end, LeaveShiftHalf.First);

		var result = AttendanceRegisterTimingCalculator.Calculate(row, assignment, [leave],
			new("Etc/UTC", TimeZoneInfo.Utc), null, noWork, "attendancePolicyUnavailable");

		result.Reason.ShouldBe(reason);
		result.AttendanceTimeZoneIssue.ShouldBe(attendanceZone == "Etc/UTC" ? "attendanceTimeZoneConflict" : "attendanceTimeZoneUnavailable");
		result.AttendanceCoverageReviewRequired.ShouldBeTrue();
		result.ExpectedStart.ShouldBeNull();
		result.CountedMissedSeconds.ShouldBe(noWork ? 0m : (decimal?)null);
		result.ElapsedPunchSeconds.ShouldBe(9000m);
	}
}
