using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Notifications;
using Shouldly;
using Volo.Abp.Threading;
using Xunit;

namespace ShikshaMitra.Application.Tests.Students.Attendance;

public class StudentNotificationRuntime_Tests
{
	[Fact]
	public void Student_events_use_the_scoped_guardian_inbox_and_safe_starter_content()
	{
		var catalogue = new StudentNotificationCatalogue([]);
		var events = catalogue.GetAll();

		events.Count(x => x.Category == "Attendance").ShouldBe(6);
		events.Count(x => x.SourceType == StudentNotificationEventKeys.AttendanceSource).ShouldBe(2);
		events.Count(x => x.SourceType == StudentNotificationEventKeys.LeaveSource).ShouldBe(2);
		foreach (var definition in events.Where(x => StudentNotificationEventKeys.IsSource(x.SourceType)))
		{
			definition.Category.ShouldBe("Attendance");
			definition.RecipientSelectors.ShouldBe(["PrimaryGuardian"]);
			definition.SupportedChannels.ShouldBe([CommunicationChannelType.InApp]);
			catalogue.GetAvailability(definition.EventKey).IsAvailable.ShouldBeFalse();
			definition.Variables.Select(x => x.Key).ShouldNotContain("reason");
		}

		var defaults = new NotificationDefaultTemplateFactory();
		var notice = defaults.Create(catalogue.Get(StudentNotificationEventKeys.AbsenceRecorded), "Guardian", CommunicationChannelType.InApp, "en");
		notice.Subject.ShouldBe("Attendance update");
		notice.Body.ShouldContain("{{attendance_date}}");
	}

	[Theory]
	[InlineData("Student.Admissions.ParentRegistrationReadyForReview", "Admissions", "AdmissionsStaff", "Registration ready for review")]
	[InlineData("Student.Onboarding.CaseReady", "Onboarding", "OnboardingStaff", "Student setup ready")]
	[InlineData("Student.Onboarding.LoginDeliveryFailed", "Onboarding", "OnboardingStaff", "Login email needs follow-up")]
	public void Lifecycle_alerts_are_staff_inbox_changes_with_safe_content(string eventKey, string category, string audience, string title)
	{
		var catalogue = new StudentNotificationCatalogue([]);
		var definition = catalogue.Get(eventKey);
		definition.Category.ShouldBe(category);
		definition.TriggerType.ShouldBe(NotificationTriggerType.Change);
		definition.DeliveryProfile.ShouldBe(NotificationDeliveryProfile.Internal);
		definition.RecipientSelectors.ShouldBe([audience]);
		definition.SupportedChannels.ShouldBe([CommunicationChannelType.InApp]);
		definition.Variables.Select(variable => variable.Key).ShouldBe(["school_name", "recipient_name", "source_link"]);
		var template = new NotificationDefaultTemplateFactory().Create(definition, audience, CommunicationChannelType.InApp, "en");
		template.Subject.ShouldBe(title);
	}

	[Fact]
	public void Register_reminders_use_the_staff_inbox_and_link_back_to_attendance()
	{
		var catalogue = new StudentNotificationCatalogue([]);
		var reminder = catalogue.Get(StudentNotificationEventKeys.RegisterUnsubmitted);

		reminder.SourceType.ShouldBe(StudentNotificationEventKeys.RegisterSource);
		reminder.TriggerType.ShouldBe(NotificationTriggerType.Due);
		reminder.RecipientSelectors.ShouldBe(["AssignedTeacher"]);
		reminder.SupportedChannels.ShouldBe([CommunicationChannelType.InApp]);
		reminder.Variables.Select(x => x.Key).ShouldNotContain("student_name");
		catalogue.GetAvailability(reminder.EventKey).IsAvailable.ShouldBeFalse();
		var template = new NotificationDefaultTemplateFactory().Create(reminder, "AssignedTeacher", CommunicationChannelType.InApp, "en");
		template.Body.ShouldContain("{{attendance_date}}");
	}

	[Theory]
	[InlineData("2026-12-01T08:29:59Z", false)]
	[InlineData("2026-12-01T08:30:00Z", true)]
	[InlineData("2026-12-01T18:29:59Z", true)]
	[InlineData("2026-12-01T18:30:00Z", false)]
	public void Register_reminder_uses_the_school_cutoff_and_closes_at_local_midnight(string instant, bool due)
	{
		var now = DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture);
		var window = StudentRegisterReminderWindow.From(now);
		window.IsDue(now).ShouldBe(due);
		if (due)
		{
			window.Revision.ShouldBe("2026-12-01");
			window.OccurrenceAt.ShouldBe(DateTimeOffset.Parse("2026-12-01T08:30:00Z"));
			window.ExpiresAt.ShouldBe(DateTimeOffset.Parse("2026-12-01T18:30:00Z"));
		}
	}

	[Fact]
	public void Low_attendance_digest_has_a_count_only_staff_template()
	{
		var catalogue = new StudentNotificationCatalogue([]);
		var digest = catalogue.Get("Student.Attendance.LowAttendanceDigest");

		digest.SourceType.ShouldBe("Student.AttendanceDigest");
		digest.TriggerType.ShouldBe(NotificationTriggerType.Due);
		digest.RecipientSelectors.ShouldBe(["AssignedTeacher"]);
		digest.SupportedChannels.ShouldBe([CommunicationChannelType.InApp]);
		digest.Variables.Select(x => x.Key).ShouldContain("student_count");
		digest.Variables.Select(x => x.Key).ShouldNotContain("student_name");
		var template = new NotificationDefaultTemplateFactory().Create(digest, "AssignedTeacher", CommunicationChannelType.InApp, "en");
		template.Body.ShouldContain("{{student_count}}");
	}

	[Theory]
	[InlineData("2026-11-29T18:29:59Z", false)]
	[InlineData("2026-11-30T03:29:59Z", false)]
	[InlineData("2026-11-30T03:30:00Z", true)]
	[InlineData("2026-11-30T18:29:59Z", true)]
	[InlineData("2026-11-30T18:30:00Z", false)]
	public void Digest_runs_on_monday_for_the_previous_closed_school_week(string time, bool due)
	{
		var now = DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture);
		var window = StudentLowAttendanceDigestWindow.DueAt(now);
		(window != null).ShouldBe(due);
		if (window == null) return;
		window.Revision.ShouldBe("2026-11-23");
		window.End.ShouldBe(new DateOnly(2026, 11, 29));
		window.Clip(new DateTime(2026, 11, 25), new DateTime(2026, 11, 28))
			.ShouldBe((new DateOnly(2026, 11, 25), new DateOnly(2026, 11, 28)));
		window.Clip(new DateTime(2026, 11, 30), new DateTime(2027, 3, 31)).ShouldBeNull();
	}

	[Theory]
	[InlineData(74.99, true, false, 0, true)]
	[InlineData(75d, false, false, 0, false)]
	[InlineData(50d, true, true, 0, false)]
	[InlineData(50d, true, false, 1, false)]
	[InlineData(null, false, false, 0, false)]
	public void Below_target_report_and_digest_require_complete_rows_below_the_threshold(double? percentage, bool below,
		bool provisional, int missing, bool counted)
	{
		AttendanceRegisterQueryService.QualifiesBelowTarget(new AttendanceSummaryDto
		{
			Percentage = percentage, IsBelowThreshold = below, IsProvisional = provisional, MissingDays = missing
		}).ShouldBe(counted);
	}

	[Fact]
	public async Task Multi_student_corrections_take_each_lock_once_in_a_consistent_order()
	{
		var locks = Substitute.For<INotificationPersonalWriteLock>();
		var cancellation = Substitute.For<ICancellationTokenProvider>();
		var capture = new StudentNotificationCapture(null!, null!, null!, null!, null!, cancellation, locks);
		var studentIds = Enumerable.Range(1, 9).Select(value => new Guid(value, 0, 0, new byte[8])).ToArray();

		await capture.LockChangesAsync(studentIds.Reverse().Append(studentIds[0]));

		var batches = locks.ReceivedCalls().Select(call => (IReadOnlyList<string>)call.GetArguments()[0]!).ToArray();
		batches.Select(batch => batch.Count).ShouldBe([4, 4, 1]);
		batches.SelectMany(batch => batch).ShouldBe(studentIds.Select(StudentNotificationCapture.StudentLock));
	}

	[Fact]
	public void Student_campaigns_are_owned_by_the_notification_workflow()
	{
		NotificationCampaignTypes.IsWorkflowOwned(" studentnotification ").ShouldBeTrue();
		NotificationCampaignTypes.IsWorkflowOwned("AcademicNotification").ShouldBeTrue();
		NotificationCampaignTypes.IsWorkflowOwned("Notification").ShouldBeFalse();
	}
}
