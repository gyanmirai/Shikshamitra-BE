using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Students.Dashboard;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students.Attendance;

public class StudentPrincipalAttendanceStreak_Tests
{
	[Fact]
	public void Streak_ends_on_latest_scheduled_day_and_only_skips_confirmed_nonworking_days()
	{
		var date = new DateOnly(2026, 12, 1);
		var enrollment = Guid.NewGuid(); var student = Guid.NewGuid(); var standard = Guid.NewGuid(); var division = Guid.NewGuid();
		AttendanceDatedStrengthFact Mark(int day) => new(student, enrollment, standard, division,
			date.AddDays(day).ToDateTime(TimeOnly.MinValue), true, true, false, AttendanceStatus.Absent, false, 0, 1)
		{ ExpectedForPercentage = true, RecordedForPercentage = true };
		bool NonWorking(Guid _, DateOnly day) => day == date.AddDays(2) || day == date.AddDays(4);
		var facts = new[] { Mark(0), Mark(1), Mark(3) };
		var candidate = StudentPrincipalAttendanceStreak.Read(facts, date.AddDays(4), NonWorking).Single();
		candidate.Dates.ShouldBe(new[] { date.AddDays(3), date.AddDays(1), date });
		StudentPrincipalAttendanceStreak.Read(facts, date.AddDays(5), NonWorking).ShouldBeEmpty();
		StudentPrincipalAttendanceStreak.Read(facts, date.AddDays(4), (_, _) => false).ShouldBeEmpty();
		StudentPrincipalAttendanceStreak.Read([Mark(0), Mark(1), Mark(3) with { ApprovedLeave = true }], date.AddDays(4), NonWorking).ShouldBeEmpty();
		StudentPrincipalAttendanceStreak.Read([Mark(0), Mark(1), Mark(3) with { Submitted = false, RecordedForPercentage = false }], date.AddDays(4), NonWorking).ShouldBeEmpty();
		StudentPrincipalAttendanceStreak.Read([Mark(0), Mark(1), Mark(3) with { ProvisionalForPercentage = true }], date.AddDays(4), NonWorking).ShouldBeEmpty();
		StudentPrincipalAttendanceStreak.Read([Mark(0), Mark(1), Mark(3), Mark(3) with { DivisionId = Guid.NewGuid() }], date.AddDays(4), NonWorking).ShouldBeEmpty();
	}

	[Fact]
	public void Division_rows_never_average_class_percentages_and_require_complete_coverage_for_low_attendance()
	{
		var date = new DateOnly(2026, 12, 1);
		var standard = Guid.NewGuid(); var first = Guid.NewGuid(); var second = Guid.NewGuid();
		AttendanceDatedStrengthFact Mark(Guid division, double credit) => new(Guid.NewGuid(), Guid.NewGuid(), standard, division,
			date.ToDateTime(TimeOnly.MinValue), true, true, false, credit == 0 ? AttendanceStatus.Absent : AttendanceStatus.Present, false, credit, 1)
		{ ExpectedForPercentage = true, RecordedForPercentage = true };
		var accumulator = new StudentAdminAttendanceAnalyticsAccumulator(includeDivisions: true);
		accumulator.AddBatch([Mark(first, 0), Mark(first, 1), Mark(second, 0) with { RecordedForPercentage = false }]);
		var submitted = new HashSet<DashboardAttendanceRegisterKey> { new(standard, first, date) };
		var divisions = accumulator.Divisions(submitted, new Dictionary<Guid, string> { [standard] = "Class 1" },
			new Dictionary<Guid, string> { [first] = "A", [second] = "B" }, (_, _) => "report");
		divisions.Select(row => row.DivisionName).ShouldBe(new[] { "A", "B" });
		divisions[0].AttendanceRate.ShouldBe(50d);
		divisions[0].Coverage.ShouldBe(100d);
		divisions[1].AttendanceRate.ShouldBeNull();
		divisions[1].Coverage.ShouldBe(0d);
	}
}
