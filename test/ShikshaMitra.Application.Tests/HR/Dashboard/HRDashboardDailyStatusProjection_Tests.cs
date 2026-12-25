using System;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Dashboard;

public class HRDashboardDailyStatusProjection_Tests
{
	[Theory]
	[InlineData(null, false, false, true, false, "NotMarked")]
	[InlineData(null, false, true, true, false, "NotMarked")]
	[InlineData(null, true, false, true, false, "OnLeave")]
	[InlineData(EmployeeAttendanceStatusType.FullDayLeave, true, false, true, false, "OnLeave")]
	[InlineData(EmployeeAttendanceStatusType.FullDayLeave, false, false, true, false, "Absent")]
	[InlineData(EmployeeAttendanceStatusType.FullDayLeave, false, false, true, true, "NotMarked")]
	[InlineData(EmployeeAttendanceStatusType.HalfDayLeave, false, false, true, true, "NotMarked")]
	[InlineData(EmployeeAttendanceStatusType.Present, true, false, true, false, "Present")]
	[InlineData(EmployeeAttendanceStatusType.HalfDayLeave, true, false, true, false, "HalfDay")]
	[InlineData(null, false, false, false, false, "NotScheduled")]
	[InlineData(EmployeeAttendanceStatusType.FullDayLeave, false, false, false, false, "NotScheduled")]
	[InlineData(EmployeeAttendanceStatusType.Present, false, false, false, false, "Present")]
	[InlineData(null, false, false, null, false, "NeedsSetup")]
	[InlineData(EmployeeAttendanceStatusType.Present, false, false, null, false, "Present")]
	public void Should_Classify_Daily_Staff_Without_Inventing_Absence(
		EmployeeAttendanceStatusType? recorded, bool fullLeave, bool halfLeave, bool? working, bool incomplete, string expected)
	{
		HRDashboardDailyStatusProjection.Classify(recorded, fullLeave, halfLeave, working, incomplete).Status.ToString().ShouldBe(expected);
	}

	[Fact]
	public void Conflicting_Attendance_Should_Preserve_Presence_And_Explain_Review()
	{
		var (status, flags) = HRDashboardDailyStatusProjection.Classify(EmployeeAttendanceStatusType.Present, true, false, true);
		status.ShouldBe(HRDashboardDailyStatus.Present);
		flags.ShouldContain(x => x.Code == HRDashboardReviewFlagCode.FullDayLeaveConflict);
	}

	[Fact]
	public void Summary_Should_Reconcile_And_Count_Review_Separately()
	{
		var rows = Enum.GetValues<HRDashboardDailyStatus>()
			.Select(status => (status, status == HRDashboardDailyStatus.Present));
		var counts = HRDashboardDailyStatusProjection.Count("2026-10-01", rows);
		(counts.Present + counts.Absent + counts.OnLeave + counts.HalfDay + counts.NotMarked + counts.NotScheduled + counts.NeedsSetup)
			.ShouldBe(counts.StaffCount);
		counts.StaffCount.ShouldBe(7);
		counts.NeedsReview.ShouldBe(1);
	}

	[Fact]
	public void Paging_Should_Filter_Before_Paging_With_Stable_Ties_For_More_Than_100_Staff()
	{
		var rows = Enumerable.Range(0, 150).Select(i => new HRDashboardStaffDto
		{
			EmployeeId = new Guid(i, 0, 0, new byte[8]), Name = "Asha Patel",
			EmployeeCode = $"STAFF-{i:D3}", Status = i % 2 == 0 ? HRDashboardDailyStatus.Present : HRDashboardDailyStatus.Absent
		}).Reverse().ToList();
		var input = new HRDashboardStaffInput { Status = "Present", SkipCount = 50, MaxResultCount = 25 };
		var page = HRDashboardDailyStatusProjection.Page(rows, input, "2026-10-01", DateTimeOffset.UtcNow);
		page.TotalCount.ShouldBe(75);
		page.Items.Count.ShouldBe(25);
		page.Items.First().EmployeeCode.ShouldBe("STAFF-100");
		page.Items.Last().EmployeeCode.ShouldBe("STAFF-148");
		var matches = rows.Where(x => HRDashboardDailyStatusProjection.MatchesSearch(x.Name, x.EmployeeCode, "staff-10")).ToList();
		page = HRDashboardDailyStatusProjection.Page(matches, input, "2026-10-01", DateTimeOffset.UtcNow);
		page.TotalCount.ShouldBe(5);
		page.Items.ShouldBeEmpty();
	}

	[Fact]
	public void Review_filter_should_select_flagged_staff_without_changing_their_primary_status()
	{
		var flagged = new HRDashboardStaffDto
		{
			Name = "B", Status = HRDashboardDailyStatus.Present,
			ReviewFlags = [new(HRDashboardReviewFlagCode.IncompletePunch, "Incomplete punch")]
		};
		var input = new HRDashboardStaffInput { Status = "Review", MaxResultCount = 1 };
		var page = HRDashboardDailyStatusProjection.Page(
			[new() { Name = "A", Status = HRDashboardDailyStatus.Present }, flagged], input, "2026-10-01", DateTimeOffset.UtcNow);
		page.TotalCount.ShouldBe(1);
		page.Items.Single().ShouldBeSameAs(flagged);
		page.Items.Single().Status.ShouldBe(HRDashboardDailyStatus.Present);
		input.Status.ShouldBe("Review");
	}

	[Fact]
	public void Duplicate_marks_should_keep_latest_status_stable_ties_and_review_evidence()
	{
		var date = new DateOnly(2026, 10, 1);
		var employee = Guid.NewGuid();
		var early = new DashboardMark(Guid.NewGuid(), employee, date, EmployeeAttendanceStatusType.FullDayLeave,
			AttendanceRecordSource.Manual, null, null, DateTime.UnixEpoch);
		var newer = early with { StatusType = EmployeeAttendanceStatusType.Present, ChangedAt = DateTime.UnixEpoch.AddHours(1) };
		var winner = newer with { Id = Guid.Empty, Source = AttendanceRecordSource.Correction };
		var next = newer with { Date = date.AddDays(1) };
		foreach (var marks in new[] { new[] { early, newer, winner, next }, new[] { next, winner, newer, early } })
		{
			var days = DashboardMark.Index(marks.ToList());
			days.Count.ShouldBe(2);
			days[(employee, date)].Source.ShouldBe(AttendanceRecordSource.Correction);
			days[(employee, date)].HasConflict.ShouldBeTrue();
			days[(employee, next.Date)].HasConflict.ShouldBeFalse();
		}
	}
}
