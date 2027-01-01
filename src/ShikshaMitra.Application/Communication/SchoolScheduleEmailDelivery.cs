using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Application.Communication;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Emailing;

namespace ShikshaMitra.Communication;

public sealed class SchoolScheduleEmailDelivery(CommunicationEmailDelivery email, IEmailSender sender,
	ConfiguredCommunicationChannels channels) : ITransientDependency
{
	internal async Task<ChannelProviderSetting?> GetProviderAsync()
	{
		var provider = await email.FindProviderAsync();
		return provider is { TemplateApprovalRequired: false } &&
			string.Equals(provider.ProviderName.Trim(), CommunicationEmailDelivery.Smtp, StringComparison.OrdinalIgnoreCase)
			? provider : null;
	}

	internal async Task<string[]> DestinationsAsync(IReadOnlyCollection<SchoolScheduleInvitee> people,
		ChannelProviderSetting provider) =>
		(await EligibleRecipientsAsync(people, provider)).Select(person => person.Email!).ToArray();

	private async Task<SchoolScheduleInvitee[]> EligibleRecipientsAsync(IReadOnlyCollection<SchoolScheduleInvitee> people,
		ChannelProviderSetting provider)
	{
		var candidates = people.Where(person => person.Email is { Length: > 0 }).ToArray();
		if (provider.ConsentRequired)
		{
			var consent = await email.ReadConsentAsync(candidates.Select(person => person.Email!));
			candidates = candidates.Where(person => consent[person.Email!].Any(id =>
				!person.EmailRecipientId.HasValue || id == person.EmailRecipientId)).ToArray();
		}
		return candidates.DistinctBy(person => person.Email, StringComparer.OrdinalIgnoreCase).ToArray();
	}

	internal async Task<bool> QueueAsync(SchoolScheduleNotice notice, IReadOnlyCollection<SchoolScheduleInvitee> people)
	{
		if (!(await channels.ReadAsync()).Contains(CommunicationChannelType.Email) ||
			await GetProviderAsync() is not { } provider) return false;
		var recipients = await EligibleRecipientsAsync(people, provider);
		if (recipients.Length == 0) return false;
		foreach (var person in recipients)
		{
			var (subject, body) = Render(notice, person);
			await sender.QueueAsync(person.Email!, subject, AnnouncementFormatRenderer.EmailHtml(body, notice.DocumentLinks), isBodyHtml: true);
		}
		return true;
	}

	internal async Task<bool> CanSendAsync(SchoolScheduleInvitee person) =>
		(await channels.ReadAsync()).Contains(CommunicationChannelType.Email) &&
		await GetProviderAsync() is { } provider && (await EligibleRecipientsAsync([person], provider)).Length == 1;

	internal async Task<CommunicationSendResult> SendAsync(Guid scheduleId, SchoolScheduleNotice notice, SchoolScheduleDirectDelivery delivery)
	{
		var (subject, body) = Render(notice, delivery.Person);
		return await new SmtpCommunicationChannelGateway(sender).SendAsync(new CommunicationSendRequest
		{
			CampaignId = scheduleId, RecipientSnapshotId = delivery.Id, Channel = CommunicationChannelType.Email,
			ProviderName = CommunicationEmailDelivery.Smtp, Destination = delivery.Person.Email!, Subject = subject,
			Body = body, HtmlBody = AnnouncementFormatRenderer.EmailHtml(body, notice.DocumentLinks), AttemptNumber = delivery.AttemptNumber
		});
	}

	internal static (string Subject, string Body) Render(SchoolScheduleNotice notice, SchoolScheduleInvitee person)
	{
		var zone = SchoolScheduleRecurrence.GetZone(notice.TimeZone ?? "Asia/Kolkata");
		if (notice.EmailFormat is not null && notice.Action is "Invited" or "Updated")
		{
			var result = AnnouncementFormatRenderer.Render(CommunicationChannelType.Email, notice.EmailFormat,
				SchoolScheduleInboxDelivery.FormatValues(notice, person), false, true);
			if (result.Errors.Count == 0 && result.Subject is { } renderedSubject)
				return (renderedSubject, result.Body);
		}
		var subject = $"{notice.Action}: {notice.Title.Replace('\r', ' ').Replace('\n', ' ').Trim()}";
		var localStart = TimeZoneInfo.ConvertTime(notice.Start, zone);
		var body = SchoolScheduleInboxDelivery.Body(notice with { Start = localStart, InboxFormat = null }) +
			$"\nTime zone: {notice.TimeZone ?? "Asia/Kolkata"}";
		if (notice.Action != "Cancelled" && !string.IsNullOrWhiteSpace(notice.ActionLink))
			body += "\n\n" + notice.ActionLink;

		var values = SchoolScheduleInboxDelivery.FormatValues(notice, person) with { Message = body,
			DocumentLinks = notice.Action == "Cancelled" ? null : notice.DocumentLinks };
		if (notice.Private || notice.Title is "Private meeting" or "Private event")
			values = values with { RecipientType = "User", RecipientName = values.Recipient?.Name, Personalization = null, DocumentLinks = null };
		return (subject, AnnouncementFormatRenderer.Render(CommunicationChannelType.Email, null, values, false, true).Body);
	}
}
