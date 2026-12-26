using System;
using Shouldly;
using Volo.Abp.Data;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionInquiryQualificationEmail_Tests
{
	[Fact]
	public void First_interest_persists_the_due_time_for_database_selection()
	{
		var inquiry = Create();
		inquiry.SetStatus(AdmissionInquiryStatus.Interested);
		var requested = inquiry.GetProperty<DateTime?>("QualificationEmailRequestedAt");
		requested.ShouldNotBeNull();
		inquiry.NextEmailDueAt.ShouldBe(requested);
	}

	[Fact]
	public void First_interest_creates_a_durable_intent_and_later_interest_does_not_restart_delivery()
	{
		var inquiry = Create();
		AdmissionInquiryQualificationEmailDispatcher.IsDue(inquiry, DateTime.UtcNow).ShouldBeFalse();
		inquiry.SetStatus(AdmissionInquiryStatus.Interested);
		var requested = inquiry.GetProperty<DateTime?>("QualificationEmailRequestedAt");
		requested.ShouldNotBeNull();
		AdmissionInquiryQualificationEmailDispatcher.IsDue(inquiry, DateTime.UtcNow).ShouldBeTrue();
		inquiry.SetQualificationEmailState("Sent", "Sent");
		inquiry.SetStatus(AdmissionInquiryStatus.NotInterested);
		inquiry.SetStatus(AdmissionInquiryStatus.Interested);
		inquiry.GetProperty<DateTime?>("QualificationEmailRequestedAt").ShouldBe(requested);
		AdmissionInquiryQualificationEmailDispatcher.IsDue(inquiry, DateTime.UtcNow).ShouldBeFalse();
		inquiry.NextEmailDueAt.ShouldBeNull();
	}

	[Theory]
	[InlineData("Pending")]
	[InlineData("PendingApproval")]
	[InlineData("Processing")]
	public void Provider_and_approval_waits_are_revisited_only_after_the_saved_retry_time(string status)
	{
		var inquiry = Create();
		inquiry.SetStatus(AdmissionInquiryStatus.Interested);
		var now = DateTime.UtcNow;
		inquiry.SetQualificationEmailState(status, "Waiting", now.AddMinutes(5));
		inquiry.NextEmailDueAt.ShouldBe(now.AddMinutes(5));
		AdmissionInquiryQualificationEmailDispatcher.IsDue(inquiry, now).ShouldBeFalse();
		AdmissionInquiryQualificationEmailDispatcher.IsDue(inquiry, now.AddMinutes(6)).ShouldBeTrue();
	}

	[Theory]
	[InlineData("Queued")]
	[InlineData("Skipped")]
	[InlineData("Failed")]
	[InlineData("NeedsReview")]
	public void Completed_or_uncertain_transport_is_never_automatically_duplicated(string status)
	{
		var inquiry = Create();
		inquiry.SetStatus(AdmissionInquiryStatus.Interested);
		inquiry.SetQualificationEmailState(status, "Complete");
		AdmissionInquiryQualificationEmailDispatcher.IsDue(inquiry, DateTime.UtcNow.AddDays(1)).ShouldBeFalse();
		inquiry.NextEmailDueAt.ShouldBeNull();
	}

	[Fact]
	public void Both_email_intents_keep_the_earliest_retry_and_clear_only_when_both_finish()
	{
		var inquiry = Create();
		AdmissionInquiryAcknowledgementEmailDispatcher.Request(inquiry);
		inquiry.NextEmailDueAt.ShouldBe(inquiry.GetProperty<DateTime?>("AcknowledgementEmailRequestedAt"));
		inquiry.SetStatus(AdmissionInquiryStatus.Interested);
		var now = DateTime.UtcNow;
		inquiry.SetAcknowledgementEmailState("Processing", now.AddMinutes(10));
		inquiry.SetQualificationEmailState("PendingApproval", "Waiting", now.AddMinutes(5));
		inquiry.NextEmailDueAt.ShouldBe(now.AddMinutes(5));
		AdmissionInquiryAcknowledgementEmailDispatcher.IsDue(inquiry, now.AddMinutes(6)).ShouldBeFalse();
		inquiry.SetQualificationEmailState("Queued", "Handed off");
		inquiry.NextEmailDueAt.ShouldBe(now.AddMinutes(10));
		AdmissionInquiryAcknowledgementEmailDispatcher.IsDue(inquiry, now.AddMinutes(10)).ShouldBeTrue();
		inquiry.SetAcknowledgementEmailState("NeedsReview");
		inquiry.NextEmailDueAt.ShouldBeNull();
	}

	[Fact]
	public void Acknowledgement_with_no_email_remains_skipped()
	{
		var inquiry = new AdmissionInquiry(Guid.NewGuid(), Guid.NewGuid(), "INQ-NO-ACK", Guid.NewGuid(), null,
			"No Email", "9876543210", null, AdmissionInquirySource.WalkIn, null);
		AdmissionInquiryAcknowledgementEmailDispatcher.Request(inquiry);
		inquiry.GetProperty<string>("AcknowledgementEmailStatus").ShouldBe("Skipped");
		inquiry.NextEmailDueAt.ShouldBeNull();
	}

	private static AdmissionInquiry Create() => new(Guid.NewGuid(), Guid.NewGuid(), "INQ-EMAIL",
		Guid.NewGuid(), Guid.NewGuid(), "Email test", "9876543210", "test@example.invalid",
		AdmissionInquirySource.WalkIn, null);
}
