using System;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceMailState_Tests
{
	private static readonly DateTime Now = new(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc);
	private static NotificationInfo Pending() => NotificationInfo.Queue(Guid.NewGuid(), Guid.NewGuid(),
		Guid.NewGuid(), DateOnly.FromDateTime(Now), EmployeeAttendanceStatusType.Present, "Example Staff", Now);

	[Fact]
	public void Expired_claim_requires_manual_verification_and_cannot_be_sent_again()
	{
		var row = Pending();
		row.TryClaim(Now, true).ShouldBeTrue();
		row.TryClaim(Now.AddMinutes(1), true).ShouldBeFalse();
		row.DeliveryStatus.ShouldBe("PROCESSING");
		row.TryClaim(Now.AddMinutes(15), true).ShouldBeFalse();
		row.DeliveryStatus.ShouldBe("UNCERTAIN");
		row.DueAt.ShouldBeNull();
		row.TryClaim(Now.AddHours(1), true).ShouldBeFalse();
		row.Attempts.ShouldBe(1);
		row.IsDelivered.ShouldBeFalse();
	}

	[Fact]
	public void Unknown_provider_response_is_never_retried()
	{
		var row = Pending();
		row.TryClaim(Now, true).ShouldBeTrue();
		row.RecordOutcome(1, Now, null, true);
		row.DeliveryStatus.ShouldBe("UNCERTAIN");
		row.DueAt.ShouldBeNull();
		row.TryClaim(Now.AddDays(1), true).ShouldBeFalse();
		row.TryRequestRetry(row.ConcurrencyStamp, Now.AddDays(1)).ShouldBeFalse();
	}

	[Fact]
	public void Explicit_temporary_rejections_back_off_and_stop_after_three_attempts()
	{
		var row = Pending();
		row.TryClaim(Now, true).ShouldBeTrue();
		row.RecordOutcome(1, Now, false, true);
		row.TryClaim(Now, true).ShouldBeFalse();
		row.TryClaim(Now.AddMinutes(1), true).ShouldBeTrue();
		row.RecordOutcome(1, Now, true, false);
		row.IsDelivered.ShouldBeFalse();
		row.RecordOutcome(2, Now.AddMinutes(1), false, true);
		row.TryClaim(Now.AddMinutes(5), true).ShouldBeFalse();
		row.TryClaim(Now.AddMinutes(6), true).ShouldBeTrue();
		row.RecordOutcome(3, Now.AddMinutes(6), false, true);
		row.DeliveryStatus.ShouldBe("FAILED");
		row.DueAt.ShouldBeNull();
		row.TryClaim(Now.AddDays(1), true).ShouldBeFalse();
		row.TryRequestRetry("stale", Now.AddDays(1)).ShouldBeFalse();
		row.TryRequestRetry(row.ConcurrencyStamp, Now.AddDays(1)).ShouldBeTrue();
		row.TryRequestRetry(row.ConcurrencyStamp, Now.AddDays(1)).ShouldBeFalse();
		row.TryClaim(Now.AddDays(1), true).ShouldBeTrue();
		row.RecordOutcome(4, Now.AddDays(1), false, true);
		row.DeliveryStatus.ShouldBe("FAILED");
		row.TryRequestRetry(row.ConcurrencyStamp, Now.AddDays(2)).ShouldBeFalse();
	}
}
