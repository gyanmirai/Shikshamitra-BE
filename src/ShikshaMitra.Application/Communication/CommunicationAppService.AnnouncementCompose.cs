using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using Volo.Abp;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private AnnouncementInboxDelivery AnnouncementInbox =>
		LazyServiceProvider.LazyGetRequiredService<AnnouncementInboxDelivery>();
	private CommunicationEmailDelivery CommunicationEmail =>
		LazyServiceProvider.LazyGetRequiredService<CommunicationEmailDelivery>();

	public async Task<AnnouncementComposePreviewDto> PreviewAnnouncementAsync(Guid academicYearId, AnnouncementComposePreviewInput input)
	{
		await CheckPolicyAsync(ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Communication.Announcements.Add);
		await RequireCampaignAcademicYearAsync(academicYearId);
		var audience = input.AudienceMode switch
		{
			"AutoGroup" => new CommunicationAudienceDefinitionDto { AutoGroup = input.AutoGroup ?? new() },
			"CustomGroup" => new CommunicationAudienceDefinitionDto { GroupIds = input.GroupIds },
			_ => throw new BusinessException("Communication:AnnouncementAudienceModeRequired")
		};
		await RequireAnnouncementAudienceScopeAsync(academicYearId, audience, allowEmpty: true);
		var channels = input.Channels.Intersect(SupportedNotificationChannels()).ToList();
		var emailSelected = channels.Contains(CommunicationChannelType.Email);
		var resolution = await ResolveAcademicAudienceAsync(Guid.Empty, audience, academicYearId, emailSelected);
		var providers = await GetAnnouncementProvidersAsync(channels.Where(channel => channel != CommunicationChannelType.InApp).ToList());
		var configured = await ReadNotificationChannelsAsync();
		var unavailable = channels.Where(channel => !configured.Contains(channel) ||
			channel != CommunicationChannelType.InApp && (!providers.TryGetValue(channel, out var provider) ||
				GetGateway(channel, provider.ProviderName) is QueueOnlyCommunicationChannelGateway)).ToHashSet();
		var inboxAccounts = channels.Contains(CommunicationChannelType.InApp) &&
			!unavailable.Contains(CommunicationChannelType.InApp)
			? await AnnouncementInbox.ResolveAsync(resolution.Recipients) : [];
		var issues = resolution.BlockingIssues.Concat(resolution.Issues)
			.Concat(unavailable.Select(channel => $"{NotificationChannelLabel(channel)} is unavailable.")).ToList();
		if (channels.Count == 0) issues.Add("Select at least one delivery channel.");
		var counts = new List<AnnouncementChannelReachDto>();
		var reachableRecipients = new HashSet<Guid>();

		foreach (var channel in channels)
		{
			var destinations = resolution.Recipients.Where(recipient => recipient.IsEligible)
				.Select(recipient => (recipient, destination: channel == CommunicationChannelType.InApp
					? inboxAccounts.GetValueOrDefault(recipient.Id)?.UserId?.ToString() ?? string.Empty
					: ResolveAnnouncementDestination(recipient, channel)))
				.Where(row => !string.IsNullOrWhiteSpace(row.destination)).ToArray();

			if (unavailable.Contains(channel))
				destinations = [];
			else if (providers.TryGetValue(channel, out var provider) && provider.ConsentRequired && destinations.Length > 0)
			{
				var keys = destinations.Select(row => row.destination).Distinct().ToArray();
				var query = await _consentRecordRepository.GetQueryableAsync();
				var consents = await AsyncExecuter.ToListAsync(query.Where(record => record.Channel == channel
					&& record.Status == CommunicationConsentStatus.OptedIn && Enumerable.Contains(keys, record.Destination))
					.Select(record => new { record.RecipientId, record.Destination }));
				var granted = consents.ToLookup(record => record.Destination);
				destinations = destinations.Where(row => granted[row.destination]
					.Any(record => !row.recipient.RecipientId.HasValue || record.RecipientId == row.recipient.RecipientId)).ToArray();
			}

			reachableRecipients.UnionWith(destinations.Select(row => row.recipient.Id));
			counts.Add(new AnnouncementChannelReachDto(
				NotificationChannelLabel(channel), destinations.Select(row => row.destination).Distinct(StringComparer.OrdinalIgnoreCase).Count()));
		}

		if (channels.Contains(CommunicationChannelType.InApp) && !unavailable.Contains(CommunicationChannelType.InApp) &&
			inboxAccounts.Count == 0)
			issues.Add("No selected recipients have an active account for In-App delivery.");

		return new AnnouncementComposePreviewDto(resolution.Recipients.Count,
			resolution.Recipients.Count - reachableRecipients.Count, counts, issues,
			resolution.BlockingIssues.Count == 0 && unavailable.Count == 0 && reachableRecipients.Count > 0,
			emailSelected ? new CommunicationEmailReach(counts.Single(count => count.Label == "Email").Reachable,
				resolution.Recipients.Count(recipient => CommunicationEmailDelivery.Address(recipient.Email).Length == 0)) : null);
	}

	private async Task<Dictionary<CommunicationChannelType, ChannelProviderSetting>> GetAnnouncementProvidersAsync(
		List<CommunicationChannelType> channels)
	{
		var providers = await GetEnabledProvidersAsync(channels.Where(channel => channel != CommunicationChannelType.Email).ToList());
		if (channels.Contains(CommunicationChannelType.Email) && await CommunicationEmail.FindProviderAsync() is { } email)
			providers.Add(CommunicationChannelType.Email, email);
		return providers;
	}

	private static void ValidateAnnouncementMessage(CreateUpdateCommunicationCampaignDto input)
	{
		if (input.AudienceDefinition.AutoGroup is { } auto && AnnouncementScopeValidation.GetIssue(auto) is { } issue)
			throw new UserFriendlyException(issue, code: "Communication:AnnouncementAudienceScopeInvalid");

		if (!string.IsNullOrWhiteSpace(input.LinkUrl) &&
			(!Uri.TryCreate(input.LinkUrl, UriKind.Absolute, out var link) ||
			(link.Scheme != Uri.UriSchemeHttps && link.Scheme != Uri.UriSchemeHttp)))
			throw new BusinessException("Communication:AnnouncementLinkInvalid");

		if (input.Attachments.Any(file => file.SizeInBytes is < 0 or > 5 * 1024 * 1024 ||
			string.IsNullOrWhiteSpace(file.Name) || file.Url == null ||
			!file.Url.StartsWith("/api/files/", StringComparison.Ordinal) ||
			file.Url[11..].Length == 0 || file.Url[11..].Any(c => c is '/' or '\\' or '?' or '#' || char.IsControl(c))))
			throw new BusinessException("Communication:AnnouncementAttachmentInvalid");
	}

	private static string ResolveAnnouncementDestination(CommunicationRecipientSnapshot recipient, CommunicationChannelType channel) =>
		channel switch
		{
			CommunicationChannelType.InApp => recipient.UserId?.ToString() ?? string.Empty,
			CommunicationChannelType.Email => CommunicationEmailDelivery.Address(recipient.Email),
			_ => ResolveDestination(recipient, channel)
		};
}
