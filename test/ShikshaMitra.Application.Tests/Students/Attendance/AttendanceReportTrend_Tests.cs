using System;
using System.Linq;
using ShikshaMitra.Students.Dashboard;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Students.Attendance;

public class AttendanceReportTrend_Tests
{
	[Fact]
	public void Below_target_details_use_only_the_last_recorded_absence_without_approved_leave()
	{
		var date = new DateTime(2026, 11, 30);
		var projection = new AttendanceReportTrend(collectBelowTarget: true);
		projection.Add([new() { Percentage = 25d, IsBelowThreshold = true, Daily = [
			new() { Date = date, Status = AttendanceStatus.Absent, Expected = true, Recorded = true },
			new() { Date = date.AddDays(1), Status = AttendanceStatus.Absent, Expected = true, Recorded = true, HasApprovedLeave = true },
			new() { Date = date.AddDays(2), Status = AttendanceStatus.Absent, Expected = true, Recorded = false }
		] }]);
		projection.BelowTargetEntries.Single().LastAbsentDate.ShouldBe(DateOnly.FromDateTime(date));
	}

	[Fact]
	public void Chart_weights_recorded_credits_and_does_not_plot_incomplete_or_unscheduled_days()
	{
		var monday = new DateTime(2026, 11, 30);
		var tuesday = monday.AddDays(1);
		var projection = new AttendanceReportTrend();
		projection.Add([
			new() { Percentage = 50d, IsBelowThreshold = true, Daily = [Day(monday, 0.5d, 1d), Day(tuesday, 1d, 1d)] },
			new() { Percentage = 75d, Daily = [Day(monday, 1d, 2d), new() { Date = tuesday, Expected = true }] },
			new() { Percentage = 20d, IsBelowThreshold = true, IsProvisional = true, MissingDays = 1 }
		]);

		var first = DateOnly.FromDateTime(monday);
		var points = projection.Points(first, first.AddDays(2));
		points.Select(point => point.Date).ShouldBe([first, first.AddDays(1), first.AddDays(2)]);
		points.Select(point => point.Percentage).ShouldBe([50d, null, null]);
		projection.BelowTargetCount.ShouldBe(2);
	}

	[Fact]
	public void Default_uses_previous_school_week_clipped_to_the_academic_year()
	{
		var first = new DateOnly(2026, 12, 1);
		var last = new DateOnly(2027, 3, 31);
		var today = new DateOnly(2026, 12, 9);
		StudentTeacherDashboardTrendReader.ResolveRange(first, last, today, null, null)
			.ShouldBe((first, new DateOnly(2026, 12, 6)));
		StudentTeacherDashboardTrendReader.ResolveRange(today, last, today, null, null).ShouldBeNull();
		Should.Throw<BusinessException>(() => StudentTeacherDashboardTrendReader.ResolveRange(first, last, today, first, null));
		Should.Throw<BusinessException>(() => StudentTeacherDashboardTrendReader.ResolveRange(first, last, today, first, today.AddDays(1)));
		Should.Throw<BusinessException>(() => StudentTeacherDashboardTrendReader.ResolveRange(first, last, last, first, first.AddDays(31)));
	}

	private static AttendanceSummaryDayDto Day(DateTime date, double present, double denominator) => new()
	{
		Date = date, Expected = true, Recorded = true, PresentCredit = present, DenominatorCredit = denominator
	};
}
