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
		ChannelProviderSetting provider)
	{
		var candidates = people.Where(person => person.Email is { Length: > 0 }).ToArray();
		if (provider.ConsentRequired)
		{
			var consent = await email.ReadConsentAsync(candidates.Select(person => person.Email!));
			candidates = candidates.Where(person => consent[person.Email!].Any(id =>
				!person.EmailRecipientId.HasValue || id == person.EmailRecipientId)).ToArray();
		}
		return candidates.Select(person => person.Email!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
	}

	internal async Task<bool> QueueAsync(SchoolScheduleNotice notice, IReadOnlyCollection<SchoolScheduleInvitee> people)
	{
		if (!(await channels.ReadAsync()).Contains(CommunicationChannelType.Email) ||
			await GetProviderAsync() is not { } provider) return false;
		var destinations = await DestinationsAsync(people, provider);
		if (destinations.Length == 0) return false;

		var subject = $"{notice.Action}: {notice.Title.Replace('\r', ' ').Replace('\n', ' ').Trim()}";
		var localStart = TimeZoneInfo.ConvertTime(notice.Start, SchoolScheduleRecurrence.GetZone(notice.TimeZone ?? "Asia/Kolkata"));
		var body = SchoolScheduleInboxDelivery.Body(notice with { Start = localStart, InboxFormat = null }) +
			$"\nTime zone: {notice.TimeZone ?? "Asia/Kolkata"}";
		if (notice.Action != "Cancelled" && !string.IsNullOrWhiteSpace(notice.ActionLink))
			body += "\n\n" + notice.ActionLink;

		foreach (var address in destinations)
			await sender.QueueAsync(address, subject, body, isBodyHtml: false);
		return true;
	}
}
