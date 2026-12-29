using System;
using System.Collections.Generic;
using ShikshaMitra.Students.Dashboard;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students.Attendance;

public class StudentTeacherAttendanceAnalyticsAccumulator_Tests
{
	[Fact]
	public void Recorded_marks_include_excluded_approved_leave_but_not_drafts_conflicting_marks_or_unresolved_registers()
	{
		var date = new DateOnly(2026, 12, 1);
		var standard = Guid.NewGuid();
		var division = Guid.NewGuid();
		AttendanceDatedStrengthFact Fact(AttendanceStatus status) => new(Guid.NewGuid(), Guid.NewGuid(), standard, division,
			date.ToDateTime(TimeOnly.MinValue), true, true, false, status, false, status == AttendanceStatus.Present ? 1 : 0, 1)
		{ ExpectedForPercentage = true, RecordedForPercentage = true };
		var conflict = Fact(AttendanceStatus.Absent);
		var result = new StudentTeacherAttendanceAnalyticsAccumulator();
		result.AddBatch([
			Fact(AttendanceStatus.Present), Fact(AttendanceStatus.Absent),
			Fact(AttendanceStatus.Absent) with { ApprovedLeave = true, ExpectedForPercentage = false, RecordedForPercentage = false, DenominatorCredit = 0 },
			Fact(AttendanceStatus.Absent) with { Submitted = false, RecordedForPercentage = false },
			conflict, conflict with { MarkConflict = true },
			Fact(AttendanceStatus.Absent) with { Date = date.AddDays(1).ToDateTime(TimeOnly.MinValue), RegisterExpected = false,
				ExpectedForPercentage = false, RecordedForPercentage = false, ProvisionalForPercentage = true }
		]);
		result.Present.ShouldBe(1);
		result.Absent.ShouldBe(1);
		result.ApprovedLeave.ShouldBe(1);
		result.HasUnresolvedRegisters.ShouldBeTrue();
		result.HasUnresolvedDay(date.AddDays(1)).ShouldBeTrue();
		result.HasUnresolvedDivision(division).ShouldBeTrue();
		var submitted = new HashSet<DashboardAttendanceRegisterKey> { new(standard, division, date) };
		var points = result.Points(date, date.AddDays(1), submitted);
		points[0].CoverageComplete.ShouldBeFalse();
		points[1].RegisterCompletion.ShouldBeNull();
	}
}
