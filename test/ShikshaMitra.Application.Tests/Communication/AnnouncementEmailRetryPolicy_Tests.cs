using System;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication;
using Shouldly;
using Xunit;

namespace ShikshaMitra.CommunicationTests;

public class AnnouncementEmailRetryPolicy_Tests
{
	private static readonly DateTimeOffset Now = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);

	[Theory]
	[InlineData(1, 1)]
	[InlineData(2, 5)]
	public void Temporary_rejection_has_bounded_staggered_backoff(int attempt, int minutes)
	{
		var delay = AnnouncementEmailRetryPolicy.GetDelay("SMTP_TEMPORARY_REJECTION", attempt, Guid.Empty, Now, Now.AddDays(2));
		delay.ShouldBe(TimeSpan.FromMinutes(minutes));
		var stagger = AnnouncementEmailRetryPolicy.GetDelay("SMTP_TEMPORARY_REJECTION", attempt,
			new Guid("00000013-0000-0000-0000-000000000000"), Now, Now.AddDays(2));
		stagger.ShouldBe(TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(19));
	}

	[Theory]
	[InlineData(1, 6)]
	[InlineData(2, 24)]
	public void Daily_quota_has_a_distinct_slow_retry(int attempt, int hours)
	{
		AnnouncementEmailRetryPolicy.GetDelay("SMTP_DAILY_QUOTA_EXCEEDED", attempt, Guid.Empty, Now, Now.AddDays(2))
			.ShouldBe(TimeSpan.FromHours(hours));
	}

	[Theory]
	[InlineData("SMTP_SEND_UNCONFIRMED")]
	[InlineData("SMTP_SEND_FAILED")]
	[InlineData("SMTP_RECIPIENT_REJECTED")]
	[InlineData("SMTP_AUTHENTICATION_FAILED")]
	[InlineData("ANNOUNCEMENT_EMAIL_WINDOW_ENDED")]
	[InlineData(null)]
	public void Permanent_unknown_and_unclassified_results_are_not_automatically_retried(string? code)
	{
		AnnouncementEmailRetryPolicy.GetDelay(code, 1, Guid.Empty, Now, Now.AddDays(2)).ShouldBeNull();
	}

	[Fact]
	public void Automatic_retries_stop_at_attempt_limit_or_due_date()
	{
		AnnouncementEmailRetryPolicy.GetDelay("SMTP_TEMPORARY_REJECTION", 3, Guid.Empty, Now, Now.AddDays(2)).ShouldBeNull();
		AnnouncementEmailRetryPolicy.GetDelay("SMTP_TEMPORARY_REJECTION", 1, Guid.Empty, Now, Now.AddMinutes(1)).ShouldBeNull();
		AnnouncementEmailRetryPolicy.GetDelay("SMTP_DAILY_QUOTA_EXCEEDED", 1, Guid.Empty, Now, Now.AddHours(5)).ShouldBeNull();
		AnnouncementEmailRetryPolicy.GetDelay("SMTP_TEMPORARY_REJECTION", 1, Guid.Empty, Now, null).ShouldBeNull();
	}

	[Fact]
	public void Automatic_retry_uses_current_recipient_identity_and_the_destination_staff_last_requested()
	{
		var tenantId = Guid.NewGuid();
		var studentId = Guid.NewGuid();
		var snapshot = new CommunicationRecipientSnapshot(Guid.NewGuid(), tenantId)
		{
			RecipientType = "ParentGuardian", RecipientId = studentId, DisplayName = "Parent of student",
			Email = "old@example.invalid"
		};
		var current = new CommunicationRecipientSnapshot(Guid.NewGuid(), tenantId)
		{
			RecipientType = "ParentGuardian", RecipientId = studentId, DisplayName = "Parent of student",
			Email = "corrected@example.invalid"
		};
		CommunicationAppService.MatchAnnouncementEmailRetryRecipient(snapshot, "corrected@example.invalid", [current]).ShouldBe(current);
		CommunicationAppService.MatchAnnouncementEmailRetryRecipient(snapshot, "old@example.invalid", [current]).ShouldBeNull();
		CommunicationAppService.MatchAnnouncementEmailRetryRecipient(snapshot, "corrected@example.invalid", [current, current]).ShouldBeNull();
		current.DisplayName = "Other guardian";
		CommunicationAppService.MatchAnnouncementEmailRetryRecipient(snapshot, "corrected@example.invalid", [current]).ShouldBeNull();
		current.DisplayName = snapshot.DisplayName;
		current.IsEligible = false;
		CommunicationAppService.MatchAnnouncementEmailRetryRecipient(snapshot, "corrected@example.invalid", [current]).ShouldBeNull();
	}
}
