using System;
using ShikshaMitra.Transport;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportOperationalReportReader_Tests
{
	[Theory]
	[InlineData(-1, 15, "Expired")]
	[InlineData(0, 15, "Expiring Soon")]
	[InlineData(15, 15, "Expiring Soon")]
	[InlineData(16, 15, "Valid")]
	[InlineData(30, 30, "Expiring Soon")]
	[InlineData(60, 60, "Expiring Soon")]
	[InlineData(61, 60, "Valid")]
	public void Expiry_filters_use_inclusive_configured_windows(int days, int horizon, string expected)
	{
		var today = new DateOnly(2026, 10, 12);
		var expiration = today.AddDays(days).ToDateTime(TimeOnly.MinValue);
		TransportOperationalReportReader.ExpiryStatus(expiration, true, today, horizon).ShouldBe(expected);
	}

	[Fact]
	public void Missing_expiry_never_appears_valid()
	{
		var today = new DateOnly(2026, 10, 12);
		TransportOperationalReportReader.ExpiryStatus(null, false, today, 30).ShouldBe("Missing");
		TransportOperationalReportReader.ExpiryStatus(null, true, today, 30).ShouldBe("No expiry");
	}

	[Fact]
	public void Attendance_exceptions_preserve_flags_and_incomplete_drop_offs()
	{
		var rider = new TransportAttendanceRider(Guid.NewGuid(), "Test", "Class 1", "A", Guid.NewGuid(), Guid.NewGuid());
		var boarded = rider with { BoardedAt = DateTimeOffset.UtcNow, FlagReason = "Follow up" };
		var completed = boarded with { DroppedAt = DateTimeOffset.UtcNow, FlagReason = null };
		var didNotRide = rider with { DidNotRideReason = "Absent" };
		TransportOperationalReportReader.AttendanceStatus(rider).ShouldBe("Unmarked");
		TransportOperationalReportReader.ExceptionsFor(rider).ShouldBe(new[] { "Unmarked" });
		TransportOperationalReportReader.AttendanceStatus(boarded).ShouldBe("Boarded");
		TransportOperationalReportReader.ExceptionsFor(boarded).ShouldBe(new[] { "Flagged", "Incomplete drop-off" });
		TransportOperationalReportReader.AttendanceStatus(completed).ShouldBe("Dropped off");
		TransportOperationalReportReader.ExceptionsFor(completed).ShouldBeEmpty();
		TransportOperationalReportReader.AttendanceStatus(didNotRide).ShouldBe("Did not ride");
		TransportOperationalReportReader.ExceptionsFor(didNotRide).ShouldBeEmpty();
	}
}
