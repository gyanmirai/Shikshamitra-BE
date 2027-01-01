using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Application.Communication;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Communication;

public class CommunicationTableAndScheduleNotice_Tests
{
	[Fact]
	public void Schedule_delivery_attempts_count_channels_and_preserve_retry_history()
	{
		var now = DateTimeOffset.UtcNow;
		var person = new SchoolScheduleInvitee(Guid.NewGuid(), Guid.NewGuid(), "Parent", false) { Email = "parent@example.test" };
		var duplicate = person with { Id = Guid.NewGuid() };
		var notice = new SchoolScheduleNotice("Invited", "Meeting", null, now, now, now.AddHours(1), [person, duplicate],
			[CommunicationChannelType.InApp, CommunicationChannelType.Email], DirectInbox: true, DirectEmail: true);
		var attempts = SchoolScheduleDirectDelivery.Create(notice, [person, duplicate]);
		Assert.Equal(2, attempts.Count);
		var email = attempts.Single(row => row.Channel == CommunicationChannelType.Email);
		email.Complete("Failed", "Rejected");
		Assert.True(email.CanRetry);
		email.Retry(Guid.NewGuid(), now);
		Assert.Equal("Sending", email.Status);
		Assert.Equal(2, email.AttemptNumber);
		Assert.Single(email.History);
		email.Complete("Failed", "Unknown acceptance", unknown: true);
		Assert.False(email.CanRetry);
		var restored = JsonSerializer.Deserialize<SchoolScheduleNotice>(JsonSerializer.Serialize(notice with { DirectDeliveries = attempts }))!;
		Assert.Equal(2, restored.DirectDeliveries!.Count);
		Assert.False(restored.DirectDeliveries.Single(row => row.Id == email.Id).CanRetry);
		Assert.True(notice.IsCurrent(now.AddDays(1)));
		Assert.False((notice with { Action = "Reminder" }).IsCurrent(now.AddDays(1)));
		Assert.False((notice with { Superseded = true }).IsCurrent(now));
	}
	[Theory]
	[InlineData(null, "")]
	[InlineData("missing-at.example", "")]
	[InlineData("Name <test@example.test>", "")]
	[InlineData("one@example.test, other@example.test", "")]
	[InlineData("  test@example.test ", "test@example.test")]
	public void Email_uses_one_valid_saved_address(string? stored, string expected)
	{
		Assert.Equal(expected, CommunicationEmailDelivery.Address(stored));
	}

	[Fact]
	public async Task Schedule_email_includes_saved_contacts_without_portal_accounts_and_deduplicates_addresses()
	{
		var people = new SchoolScheduleInvitee[]
		{
			new(Guid.NewGuid(), null, "Parent", false) { Email = "parent@example.test" },
			new(Guid.NewGuid(), Guid.NewGuid(), "Parent", false) { Email = "Parent@example.test" },
			new(Guid.NewGuid(), Guid.NewGuid(), "Missing address", false)
		};
		var provider = new ChannelProviderSetting(Guid.Empty, Guid.NewGuid()) { ConsentRequired = false };
		var delivery = new SchoolScheduleEmailDelivery(null!, null!, null!);

		Assert.Equal("parent@example.test", Assert.Single(await delivery.DestinationsAsync(people, provider)));
	}

	[Fact]
	public void Schedule_email_is_not_also_dispatched_by_notification_rules()
	{
		var now = DateTimeOffset.UtcNow;
		var notice = new SchoolScheduleNotice("Invited", "Meeting", null, now, now, now.AddDays(1), null,
			[CommunicationChannelType.InApp, CommunicationChannelType.Email, CommunicationChannelType.Sms],
			DirectInbox: true, DirectEmail: true);

		Assert.Equal([CommunicationChannelType.Sms], notice.RuleChannels);
		Assert.Equal([CommunicationChannelType.Email, CommunicationChannelType.Sms],
			(notice with { DirectEmail = false }).RuleChannels);
	}

	[Fact]
	public void Tabular_criteria_allow_alternatives_per_column_and_compare_raw_values()
	{
		var groups = CommunicationColumnFilter.Read("""
			[
				{"column":"name","type":"startsWith","value":"School"},
				{"column":"name","type":"endsWith","value":"Team"},
				{"column":"members","type":"between","value":{"min":"2","max":"8"}},
				{"column":"start","type":"equals","value":"16-12-2026 14:00"}
			]
			""", "name", "members", "start");

		Assert.Equal(3, groups.Length);
		Assert.Collection(groups[0],
			item => Assert.True(item.Text("school group")),
			item => Assert.True(item.Text("Primary Team")));
		Assert.True(Assert.Single(groups[1]).Number(2));
		Assert.False(Assert.Single(groups[1]).Number(9));
		var start = new DateTimeOffset(2026, 12, 16, 8, 30, 49, TimeSpan.Zero);
		Assert.True(Assert.Single(groups[2]).Date(start, SchoolScheduleRecurrence.GetZone("Asia/Kolkata")));
		Assert.Throws<UserFriendlyException>(() => CommunicationColumnFilter.Read(
			"""[{"column":"actions","type":"contains","value":"edit"}]""", "name"));
	}

	[Fact]
	public void In_app_schedule_notice_uses_the_saved_subject_body_and_recipient()
	{
		var start = new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
		var notice = new SchoolScheduleNotice("Invited", "Parent meeting", null, start, start.AddDays(-1),
			start.AddHours(1), null, [CommunicationChannelType.InApp], true, "Meeting", "Review this term.",
			new AnnouncementChannelFormatDto
			{
				Channel = CommunicationChannelType.InApp,
				Subject = "{{title}} for {{recipient_name}}",
				Body = "{{message}} Starts at {{publish_at}}.\n{{document_link}}"
			}, start.AddHours(1), "Asia/Kolkata");
		var person = new SchoolScheduleInvitee(Guid.NewGuid(), Guid.NewGuid(), "Aarav", false);
		var rendered = SchoolScheduleInboxDelivery.Render(notice, person);
		Assert.Equal("Parent meeting for Aarav", rendered.Title);
		Assert.Equal("Review this term. Starts at 17/12/2026 14:30.", rendered.Body);

		var fallback = SchoolScheduleInboxDelivery.Render(notice with { InboxFormat = null }, person);
		Assert.Equal("Parent meeting", fallback.Title);
		Assert.Contains("You are invited", fallback.Body);
	}

	[Theory]
	[InlineData("Meeting")]
	[InlineData("Event")]
	public void Schedule_email_uses_the_saved_format_and_actual_recipient(string kind)
	{
		var start = new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
		var format = new AnnouncementChannelFormatDto
		{
			Channel = CommunicationChannelType.Email,
			Subject = "{{title}} for {{recipient_name}}",
			Body = "{{message}} Starts at {{publish_at}}."
		};
		var form = new SchoolScheduleInput { Kind = kind, Title = "School planning", Description = "<p>Review this term.</p>", EmailFormat = format };
		var entry = new SchoolSchedule(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), start.AddDays(-1));
		new SchoolScheduleState { Form = form }.Save(entry, scheduled: false);
		form = SchoolScheduleState.Read(entry).Form;
		Assert.Equal(format.Subject, form.EmailFormat?.Subject);
		Assert.Equal(format.Body, form.EmailFormat?.Body);
		var preview = SchoolScheduleInboxDelivery.Preview(form, new("first", start, start.AddHours(1)),
			"Aarav", requireContent: true, channel: CommunicationChannelType.Email);
		Assert.Empty(preview.Errors);
		var notice = new SchoolScheduleNotice("Invited", form.Title, null, start, start.AddDays(-1),
			start.AddHours(1), null, [CommunicationChannelType.Email], Kind: kind, Message: "Review this term.",
			End: start.AddHours(1), TimeZone: form.TimeZone, DirectEmail: true, EmailFormat: form.EmailFormat);
		var rendered = SchoolScheduleEmailDelivery.Render(notice, new(Guid.NewGuid(), null, "Aarav", false));
		Assert.Equal(preview.Subject, rendered.Subject);
		Assert.Equal(preview.Body, rendered.Body);
		Assert.Equal("School planning for Aarav", rendered.Subject);
		Assert.Contains("17/12/2026 14:30", rendered.Body);
		Assert.StartsWith("Cancelled:", SchoolScheduleEmailDelivery.Render(notice with { Action = "Cancelled" },
			new(Guid.NewGuid(), null, "Aarav", false)).Subject);
	}

	[Theory]
	[InlineData("Meeting")]
	[InlineData("Event")]
	public void Schedule_formats_render_each_recipients_saved_class(string kind)
	{
		var start = new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
		var inboxFormat = new AnnouncementChannelFormatDto
		{
			Channel = CommunicationChannelType.InApp,
			Subject = "{{student_class}}",
			Body = "{{message}} {{student_class}} {{student_division}}"
		};
		var emailFormat = new AnnouncementChannelFormatDto
		{
			Channel = CommunicationChannelType.Email,
			Subject = inboxFormat.Subject,
			Body = inboxFormat.Body
		};
		var form = new SchoolScheduleInput { Kind = kind, Title = "Planning", Description = "<p>Attend the meeting.</p>",
			InboxFormat = inboxFormat, EmailFormat = emailFormat };
		var fields = AnnouncementFormatRenderer.ReferencedRecipientFields([inboxFormat, emailFormat]);
		Assert.True(fields.SetEquals(["student_class", "student_division"]));
		var students = new SchoolScheduleInvitee[]
		{
			new(Guid.NewGuid(), Guid.NewGuid(), "Student", false, Guid.NewGuid(), "student")
				{ Personalization = new() { ["student_class"] = "Class 7", ["student_division"] = "A" } },
			new(Guid.NewGuid(), Guid.NewGuid(), "Parent", false, Guid.NewGuid(), "guardian")
				{ Personalization = new() { ["student_class"] = "Class 9", ["student_division"] = "B" } }
		};
		var entry = new SchoolSchedule(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), start.AddDays(-1));
		new SchoolScheduleState { Form = form, Invitees = [..students] }.Save(entry);
		var stored = SchoolScheduleState.Read(entry);
		var notice = new SchoolScheduleNotice("Invited", form.Title, null, start, start.AddDays(-1), start.AddHours(1), null,
			[CommunicationChannelType.InApp, CommunicationChannelType.Email], Kind: kind, Message: "Attend the meeting.",
			InboxFormat: stored.Form.InboxFormat, EmailFormat: stored.Form.EmailFormat);
		Assert.Empty(SchoolScheduleInboxDelivery.Preview(form, null, requireContent: true).Errors);
		foreach (var person in stored.Invitees)
		{
			var expected = person.PortalAccountType == "student" ? ("Class 7", "Attend the meeting. Class 7 A")
				: ("Class 9", "Attend the meeting. Class 9 B");
			Assert.Equal(expected, SchoolScheduleInboxDelivery.Render(notice, person));
			Assert.Equal((expected.Item1, $"Dear {person.Name},\n\n{expected.Item2}"), SchoolScheduleEmailDelivery.Render(notice, person));
		}
	}

	[Fact]
	public void Guardian_email_uses_clean_name_separate_student_context_and_safe_file_links()
	{
		const string links = "Agenda & notes.pdf: https://school.example/api/communication/documents?file=agenda.pdf\n" +
			"<sports>.png: https://school.example/api/communication/documents?file=sports.png";
		var values = new AnnouncementFormatValues("Sports", "Bring a kit.\nSecond line.", null, null, null,
			"Rajeshbhai (Father of Keyur Siddhapura)", TimeZoneInfo.Utc, "ParentGuardian",
			Personalization: new Dictionary<string, string> { ["student_name"] = "Keyur Siddhapura", ["student_class"] = "Std 8", ["student_division"] = "8-A" },
			DocumentLinks: links);
		var legacy = new AnnouncementChannelFormatDto { Channel = CommunicationChannelType.Email,
			Body = "Hello {{recipient_name}},\n\n{{message}}\n\n{{document_link}}" };
		var result = AnnouncementFormatRenderer.Render(CommunicationChannelType.Email, legacy, values, false, true);
		Assert.Empty(result.Errors);
		Assert.StartsWith("Dear Rajeshbhai,\n\nRegarding: Keyur Siddhapura, Std 8-A\n\nBring a kit.\nSecond line.", result.Body);
		Assert.DoesNotContain("Father of", result.Body);
		var html = AnnouncementFormatRenderer.EmailHtml(result.Body, links);
		Assert.Contains("<strong>Attachments</strong>", html);
		Assert.Contains("href=\"https://school.example/api/communication/documents?file=agenda.pdf\">Agenda &amp; notes.pdf</a>", html);
		Assert.Contains("&lt;sports&gt;.png</a>", html);
		Assert.DoesNotContain(".pdf: https://", html);
		Assert.DoesNotContain("<sports>", html);
	}

	[Theory]
	[InlineData("Invited")]
	[InlineData("Updated")]
	[InlineData("Reminder")]
	[InlineData("Cancelled")]
	public void Schedule_guardian_email_uses_same_clean_greeting(string action)
	{
		var now = DateTimeOffset.UtcNow;
		var notice = new SchoolScheduleNotice(action, "Sports", null, now, now, now.AddDays(1), null,
			[CommunicationChannelType.Email], Message: "Bring a kit.");
		var person = new SchoolScheduleInvitee(Guid.NewGuid(), null, "Father of Keyur Siddhapura", false, Guid.NewGuid(), "guardian");
		var result = SchoolScheduleEmailDelivery.Render(notice, person);
		Assert.StartsWith("Dear Parent/Guardian,\n\nRegarding: Keyur Siddhapura\n\n", result.Body);
		Assert.DoesNotContain("Father of", result.Body);
		var privateResult = SchoolScheduleEmailDelivery.Render(notice with { Private = true }, person);
		Assert.DoesNotContain("Keyur Siddhapura", privateResult.Body);
	}

	[Theory]
	[InlineData("Meeting")]
	[InlineData("Event")]
	public void In_app_schedule_preview_accepts_the_default_format_with_documents(string kind)
	{
		var form = new SchoolScheduleInput
		{
			Kind = kind,
			Title = "School planning",
			Description = "<p>Review this term.</p>",
			Attachments = [new(Guid.NewGuid(), "Agenda.pdf", "application/pdf", 512, null)],
			InboxFormat = new AnnouncementChannelFormatDto
			{
				Channel = CommunicationChannelType.InApp,
				Body = "{{message}}\n{{action_link}}\n{{document_link}}"
			}
		};

		var result = SchoolScheduleInboxDelivery.Preview(form, null, requireContent: true);

		Assert.Empty(result.Errors);
		Assert.Equal("School planning", result.Subject);
		Assert.Equal("Review this term.\n/school-schedule", result.Body);
	}

	[Fact]
	public void In_person_schedule_action_field_uses_the_saved_schedule_link()
	{
		var start = DateTimeOffset.UtcNow;
		var notice = new SchoolScheduleNotice("Invited", "Parent meeting", null, start, start, start.AddDays(1), null,
			[CommunicationChannelType.InApp], Message: "Meet the teacher.", InboxFormat: new AnnouncementChannelFormatDto
			{ Channel = CommunicationChannelType.InApp, Body = "{{message}}\n{{action_link}}" });
		var person = new SchoolScheduleInvitee(Guid.NewGuid(), Guid.NewGuid(), "Parent", false);
		const string scheduleLink = "/school-schedule?scheduleId=11111111-1111-4111-8111-111111111111";
		Assert.Equal("Meet the teacher.\n" + scheduleLink, SchoolScheduleInboxDelivery.Render(notice, person, scheduleLink).Body);
		Assert.Equal("Meet the teacher.\nhttps://example.test/join", SchoolScheduleInboxDelivery.Render(
			notice with { ActionLink = "https://example.test/join" }, person, scheduleLink).Body);
	}
}
