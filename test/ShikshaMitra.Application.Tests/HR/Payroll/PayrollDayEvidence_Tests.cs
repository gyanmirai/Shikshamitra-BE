using System;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Services;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class PayrollDayEvidence_Tests
{
	private static readonly DateOnly Day = new(2026, 9, 15);

	private static PayrollCoverageFact Approval() => new(Guid.NewGuid(), Guid.NewGuid(), Day, Day,
		LeaveShiftHalf.First, "Asia/Kolkata", new(9, 0), new(13, 0), new(13, 0), new(17, 0), Guid.NewGuid());

	[Fact]
	public void Half_day_with_units_and_no_punches_keeps_approved_zone()
	{
		var leave = Approval();
		var day = PayrollDayEvidence.Resolve(Day, null, [leave], null, new PayrollLeaveUnits(0.5m, 0m), "Etc/UTC");

		day.Mode.ShouldBe(FrozenAttendanceMode.ApprovedHalfNoAttendance);
		day.Zone.ShouldBe(leave.Zone);
		day.MayUseCurrentZone.ShouldBeFalse();
		day.RequiresReview.ShouldBeFalse();
	}

	[Fact]
	public void Overlapping_approvals_require_review_instead_of_picking_one_window()
	{
		var leave = Approval();
		var conflict = leave with { Id = Guid.NewGuid(), Zone = "Etc/UTC" };
		var day = PayrollDayEvidence.Resolve(Day, null, [leave, conflict], null, new PayrollLeaveUnits(0.5m, 0m), "Etc/UTC");

		day.Leave.ShouldBeNull();
		day.Mode.ShouldBeNull();
		day.Unresolved.ShouldBeTrue();
		day.MayUseCurrentZone.ShouldBeFalse();
		day.RequiresReview.ShouldBeTrue();
	}

	[Theory]
	[InlineData("Asia/Kolkata", false)]
	[InlineData("Invalid/Zone", true)]
	public void Accepted_evidence_does_not_fall_back_to_todays_zone(string zone, bool requiresReview)
	{
		var day = PayrollDayEvidence.Resolve(Day.AddDays(1),
			new EmployeeAttendance { AcceptedSchoolTimeZoneId = zone }, [Approval()], null, null, "Etc/UTC");

		day.Mode.ShouldBe(FrozenAttendanceMode.CanonicalOrdinary);
		day.Zone.ShouldBe(zone);
		day.Leave.ShouldBeNull();
		day.MayUseCurrentZone.ShouldBeFalse();
		day.RequiresReview.ShouldBe(requiresReview);
	}
}
