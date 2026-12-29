using System;
using System.Collections.Generic;
using ShikshaMitra.Students.Dashboard;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Students.Attendance;

public class StudentAdminAttendanceAnalyticsAccumulator_Tests
{
	[Fact]
	public void Weekly_rates_use_weighted_credits_and_do_not_treat_missing_or_excluded_days_as_absences()
	{
		var monday = new DateOnly(2026, 11, 30);
		var firstClass = Guid.NewGuid();
		var firstDivision = Guid.NewGuid();
		var secondClass = Guid.NewGuid();
		var secondDivision = Guid.NewGuid();
		var result = new StudentAdminAttendanceAnalyticsAccumulator();
		var submitted = new HashSet<DashboardAttendanceRegisterKey> {
			new(firstClass, firstDivision, monday), new(secondClass, secondDivision, monday),
			new(firstClass, firstDivision, monday.AddDays(8)) };
		result.AddBatch([
			Fact(firstClass, firstDivision, monday, 1, 1), Fact(firstClass, firstDivision, monday, 0.5, 1),
			Fact(secondClass, secondDivision, monday, 0, 1),
			Fact(secondClass, secondDivision, monday, 0, 0) with { ExpectedForPercentage = false, RecordedForPercentage = false },
			Fact(firstClass, firstDivision, monday.AddDays(8), 1, 1),
			Fact(secondClass, secondDivision, monday.AddDays(8), 0, 1) with { RecordedForPercentage = false }
		]);
		var weekly = result.Points(monday, monday.AddDays(13), "week", submitted);
		weekly.Count.ShouldBe(2);
		weekly[0].AttendanceRate.ShouldBe(50d);
		weekly[0].RegisterCompletion.ShouldBe(100d);
		weekly[1].AttendanceRate.ShouldBeNull();
		weekly[1].RegisterCompletion.ShouldBe(50d);
		var byClass = result.Classes(submitted, new Dictionary<Guid, string> { [firstClass] = "A", [secondClass] = "B" }, _ => "report");
		byClass[0].AttendanceRate.ShouldBe(83.33d);
		byClass[1].AttendanceRate.ShouldBeNull();
	}

	[Fact]
	public void Unresolved_calendar_dates_do_not_inflate_registers_or_claim_complete_coverage()
	{
		var date = new DateOnly(2026, 12, 1);
		var standard = Guid.NewGuid();
		var division = Guid.NewGuid();
		var result = new StudentAdminAttendanceAnalyticsAccumulator();
		result.AddBatch([
			Fact(standard, division, date, 1, 1),
			Fact(standard, division, date.AddDays(1), 0, 0) with { RegisterExpected = false,
				ExpectedForPercentage = false, RecordedForPercentage = false, ProvisionalForPercentage = true }
		]);
		var submitted = new HashSet<DashboardAttendanceRegisterKey> { new(standard, division, date) };
		var point = result.Points(date, date.AddDays(1), "week", submitted)[0];
		point.ExpectedRegisters.ShouldBe(1);
		point.SubmittedRegisters.ShouldBe(1);
		point.RegisterCompletion.ShouldBeNull();
		point.AttendanceRate.ShouldBeNull();
		point.CoverageComplete.ShouldBeFalse();
		var byClass = result.Classes(submitted, new Dictionary<Guid, string> { [standard] = "A" }, _ => "report")[0];
		byClass.Coverage.ShouldBeNull();
		byClass.AttendanceRate.ShouldBeNull();
	}

	[Fact]
	public void Default_period_is_thirty_school_days_clipped_to_the_year_and_explicit_future_periods_fail()
	{
		var yearStart = new DateOnly(2026, 12, 6);
		var yearEnd = new DateOnly(2027, 3, 31);
		var today = new DateOnly(2026, 12, 31);
		StudentAdminDashboardAttendanceAnalyticsService.ResolveRange(yearStart, yearEnd, today, null, null)
			.ShouldBe((yearStart, today));
		StudentAdminDashboardAttendanceAnalyticsService.ResolveRange(yearStart, yearEnd, yearEnd.AddDays(5), null, null)
			.ShouldBe((yearEnd.AddDays(-29), yearEnd));
		StudentAdminDashboardAttendanceAnalyticsService.ResolveRange(yearStart, yearEnd, yearStart.AddDays(-1), null, null).ShouldBeNull();
		Should.Throw<BusinessException>(() => StudentAdminDashboardAttendanceAnalyticsService.ResolveRange(yearStart, yearEnd, today, yearStart, today.AddDays(1)));
	}

	private static AttendanceDatedStrengthFact Fact(Guid standardId, Guid divisionId, DateOnly date, double credit, double denominator) =>
		new(Guid.NewGuid(), Guid.NewGuid(), standardId, divisionId, date.ToDateTime(TimeOnly.MinValue), true, true,
			false, credit > 0 ? AttendanceStatus.Present : AttendanceStatus.Absent, false, credit, denominator)
		{ ExpectedForPercentage = true, RecordedForPercentage = true };
}
