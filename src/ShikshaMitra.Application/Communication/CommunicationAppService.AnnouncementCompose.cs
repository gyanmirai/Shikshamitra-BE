using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using Volo.Abp;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	public async Task<AnnouncementComposePreviewDto> PreviewAnnouncementAsync(Guid academicYearId, AnnouncementComposePreviewInput input)
	{
		await RequireAcademicAudienceLookupAsync(academicYearId);
		var audience = input.AudienceMode switch
		{
			"AutoGroup" => new CommunicationAudienceDefinitionDto { AutoGroup = input.AutoGroup ?? new() },
			"CustomGroup" => new CommunicationAudienceDefinitionDto { GroupIds = input.GroupIds },
			_ => throw new BusinessException("Communication:AnnouncementAudienceModeRequired")
		};
		var resolution = await ResolveAcademicAudienceAsync(Guid.Empty, audience, academicYearId);
		var channels = input.Channels.Intersect(SupportedNotificationChannels()).ToList();
		var providers = await GetEnabledProvidersAsync(channels);
		var configured = await ReadNotificationChannelsAsync();
		var unavailable = channels.Where(channel => !configured.Contains(channel) ||
			!providers.TryGetValue(channel, out var provider) ||
			GetGateway(channel, provider.ProviderName) is QueueOnlyCommunicationChannelGateway).ToHashSet();
		var issues = resolution.BlockingIssues.Concat(resolution.Issues)
			.Concat(unavailable.Select(channel => $"{NotificationChannelLabel(channel)} is unavailable.")).ToList();
		if (channels.Count == 0) issues.Add("Select at least one delivery channel.");
		var counts = new List<AnnouncementChannelReachDto>();
		var reachableRecipients = new HashSet<Guid>();

		foreach (var channel in channels)
		{
			var destinations = resolution.Recipients.Where(recipient => recipient.IsEligible)
				.Select(recipient => (recipient, destination: ResolveAnnouncementDestination(recipient, channel)))
				.Where(row => !string.IsNullOrWhiteSpace(row.destination)).ToArray();

			if (!providers.TryGetValue(channel, out var provider) || unavailable.Contains(channel))
				destinations = [];
			else if (provider.ConsentRequired && channel != CommunicationChannelType.InApp && destinations.Length > 0)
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

		return new AnnouncementComposePreviewDto(resolution.Recipients.Count,
			resolution.Recipients.Count - reachableRecipients.Count, counts, issues,
			resolution.BlockingIssues.Count == 0 && unavailable.Count == 0 && reachableRecipients.Count > 0);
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
		channel == CommunicationChannelType.InApp
			? recipient.UserId?.ToString() ?? string.Empty
			: ResolveDestination(recipient, channel);
}
