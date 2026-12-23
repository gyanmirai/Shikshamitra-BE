using System;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.WorkShifts;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class HalfDayLeaveWindowResolver_Tests
{
	private static readonly DateOnly WorkDate = new(2026, 7, 6);

	[Fact]
	public void The_second_half_gets_the_odd_second_and_both_choices_use_the_same_boundary()
	{
		var assignment = CreateAssignment(new TimeOnly(7, 0), new TimeOnly(12, 0, 1));
		var first = HalfDayLeaveWindowResolver.Resolve(assignment, WorkDate, LeaveShiftHalf.First, TimeZoneInfo.Utc);
		var second = HalfDayLeaveWindowResolver.Resolve(assignment, WorkDate, LeaveShiftHalf.Second, TimeZoneInfo.Utc);

		first.LeaveStart.ShouldBe(new TimeOnly(7, 0));
		first.LeaveEnd.ShouldBe(new TimeOnly(9, 30));
		first.ExpectedWorkStart.ShouldBe(first.LeaveEnd);
		first.ExpectedWorkEnd.ShouldBe(new TimeOnly(12, 0, 1));
		second.LeaveStart.ShouldBe(first.ExpectedWorkStart);
		second.LeaveEnd.ShouldBe(first.ExpectedWorkEnd);
		second.ExpectedWorkStart.ShouldBe(first.LeaveStart);
		second.ExpectedWorkEnd.ShouldBe(first.LeaveEnd);
	}

	[Fact]
	public void Approval_requires_matching_shift_evidence_and_cancellation_preserves_it()
	{
		var assignment = CreateAssignment(new TimeOnly(7, 0), new TimeOnly(12, 0));
		var date = new DateTimeOffset(WorkDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
		var leave = EmployeeLeave.Create(Guid.NewGuid(), assignment.TenantId, assignment.EmployeeId,
			Guid.NewGuid(), Guid.NewGuid(), LeavePaidType.Paid, date, date, "Leave", true, shiftHalf: LeaveShiftHalf.First);
		var differentHalf = HalfDayLeaveWindowResolver.Resolve(assignment, WorkDate, LeaveShiftHalf.Second, TimeZoneInfo.Utc);
		var acceptedHalf = HalfDayLeaveWindowResolver.Resolve(assignment, WorkDate, LeaveShiftHalf.First, TimeZoneInfo.Utc);

		Should.Throw<BusinessException>(() => leave.RecordApproval(LeavePaidType.Paid, 0.5m, null));
		Should.Throw<BusinessException>(() => leave.RecordApproval(LeavePaidType.Paid, 0.5m, differentHalf));
		Should.Throw<BusinessException>(() => leave.RecordApproval(LeavePaidType.Paid, 0m, acceptedHalf))
			.Code.ShouldBe(HRErrorCodes.LeaveNoBusinessDaysInRange);
		leave.Status.ShouldBe(EmployeeLeaveStatusType.Pending);
		leave.ApprovedShiftAssignmentId.ShouldBeNull();

		leave.RecordApproval(LeavePaidType.Paid, 0.5m, acceptedHalf);
		leave.Cancel(allowApproved: true);

		leave.Status.ShouldBe(EmployeeLeaveStatusType.Cancelled);
		leave.ApprovedLeaveUnits.ShouldBe(0.5m);
		leave.ApprovedShiftAssignmentId.ShouldBe(assignment.Id);
		leave.ApprovedLeaveStart.ShouldBe(acceptedHalf.LeaveStart);
		leave.ApprovedExpectedWorkEnd.ShouldBe(acceptedHalf.ExpectedWorkEnd);
		leave.ApprovedSchoolTimeZoneId.ShouldBe(TimeZoneInfo.Utc.Id);
	}

	[Theory]
	[InlineData(0, 1)]
	[InlineData(1, 60)]
	public void Fractional_or_unsplittable_shifts_are_rejected(int fractionalMilliseconds, int durationSeconds)
	{
		var start = new TimeOnly(7, 0, 0, fractionalMilliseconds);
		var assignment = CreateAssignment(start, start.Add(TimeSpan.FromSeconds(durationSeconds)));

		Should.Throw<BusinessException>(() =>
			HalfDayLeaveWindowResolver.Resolve(assignment, WorkDate, LeaveShiftHalf.First, TimeZoneInfo.Utc))
			.Code.ShouldBe(HRErrorCodes.LeaveHalfDayBoundaryInvalid);
	}

	[Theory]
	[InlineData(3, 8)]
	[InlineData(11, 1)]
	public void A_gap_or_repeated_hour_at_the_midpoint_is_rejected(int month, int day)
	{
		var date = new DateOnly(2026, month, day);
		var assignment = CreateAssignment(
			month == 3 ? new TimeOnly(0, 30) : new TimeOnly(0, 0),
			month == 3 ? new TimeOnly(4, 30) : new TimeOnly(3, 0),
			date);
		var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

		Should.Throw<BusinessException>(() =>
			HalfDayLeaveWindowResolver.Resolve(assignment, date, LeaveShiftHalf.First, zone))
			.Code.ShouldBe(HRErrorCodes.LeaveHalfDayBoundaryInvalid);
	}

	private static EmployeeShiftAssignment CreateAssignment(TimeOnly start, TimeOnly end, DateOnly? effectiveFrom = null)
	{
		var shift = new EmployeeWorkShift(Guid.NewGuid(), Guid.NewGuid(), "Synthetic shift", start, end);
		return new EmployeeShiftAssignment(Guid.NewGuid(), Guid.NewGuid(), shift, effectiveFrom ?? WorkDate);
	}
}
