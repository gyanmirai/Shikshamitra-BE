using System;
using System.Threading.Tasks;
using ShikshaMitra.Application.Communication;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Communication;

public class CommunicationTableAndScheduleNotice_Tests
{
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
		var rendered = SchoolScheduleInboxDelivery.Render(notice, "Aarav");
		Assert.Equal("Parent meeting for Aarav", rendered.Title);
		Assert.Equal("Review this term. Starts at 17/12/2026 14:30.", rendered.Body);

		var fallback = SchoolScheduleInboxDelivery.Render(notice with { InboxFormat = null }, "Aarav");
		Assert.Equal("Parent meeting", fallback.Title);
		Assert.Contains("You are invited", fallback.Body);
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
		Assert.Equal("Review this term.", result.Body);
	}
}
