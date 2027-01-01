using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ShikshaMitra.Common.Files;
using ShikshaMitra.Communication;
using Volo.Abp;
using Volo.Abp.Validation;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private string AnnouncementDocumentLinks(IReadOnlyList<CommunicationAttachmentDto> attachments)
	{
		var configuration = LazyServiceProvider.LazyGetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
		const string prefix = "/api/files/";
		var links = new List<string>();
		foreach (var file in attachments.Where(file => file?.Url?.StartsWith(prefix, StringComparison.Ordinal) == true))
		{
			var name = Uri.UnescapeDataString(file.Url[prefix.Length..]);
			if (string.IsNullOrWhiteSpace(name) || name.Contains("..", StringComparison.Ordinal) ||
				name.Any(character => character is '/' or '\\' or '?' or '#' || char.IsControl(character))) continue;
			var link = AnnouncementFormatRenderer.AbsoluteDocumentLink(configuration["App:ClientUrl"],
				$"/api/communication/documents?file={Uri.EscapeDataString(name)}");
			if (link != null) links.Add(AnnouncementFormatRenderer.DocumentLine(file.Name, link));
		}
		return string.Join("\n", links);
	}

	private const string AnnouncementFormatsKey = "channelFormats";

	public async Task<List<AnnouncementFormatPreviewDto>> PreviewAnnouncementFormatsAsync(Guid academicYearId,
		AnnouncementFormatPreviewInput input)
	{
		await CheckPolicyAsync(ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Communication.Announcements.Add);
		await RequireCampaignAcademicYearAsync(academicYearId);
		ValidateAnnouncementFormatSelection(input.Channels, input.ChannelFormats);

		var message = AnnouncementFormatRenderer.PlainMessage(input.Message ?? string.Empty);
		var values = new AnnouncementFormatValues(input.Title ?? string.Empty, message, NormalizeAnnouncementLink(input.LinkUrl),
			input.StartDate, input.EndDate, "Aarav Shah", AnnouncementSchoolTimeZone,
			Personalization: AnnouncementFormatRenderer.StudentPreviewFields, HasDocuments: input.HasDocuments);

		return input.Channels.Select(channel => AnnouncementFormatRenderer.Render(channel,
			input.ChannelFormats.Find(format => format.Channel == channel), values, preview: true, requireContent: false)).ToList();
	}

	private static string? NormalizeAnnouncementLink(string? value) =>
		Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "https" or "http" ? url.AbsoluteUri : null;

	private static void ValidateAnnouncementFormatSelection(IReadOnlyCollection<CommunicationChannelType> channels,
		IReadOnlyCollection<AnnouncementChannelFormatDto> formats)
	{
		var supported = SupportedNotificationChannels();
		if (channels.Count != channels.Distinct().Count() || channels.Except(supported).Any())
			throw new AbpValidationException("Check selected channels.",
				[new ValidationResult("Select each supported channel once.", ["notification_preferences"])]);
		if (formats.Count > supported.Count || formats.Any(format => format == null || !channels.Contains(format.Channel)) ||
			formats.Select(format => format.Channel).Distinct().Count() != formats.Count)
			throw new AbpValidationException("Check channel formats.",
				[new ValidationResult("Supply one format per selected channel.", ["channelFormats"])]);
	}

	private static string StoreCampaignConfiguration(CreateUpdateCommunicationCampaignDto input, string savedConfiguration)
	{
		if (!string.Equals(input.CampaignType, "Announcement", StringComparison.OrdinalIgnoreCase))
			return Serialize(input.AudienceDefinition);

		var previousFormats = ReadAnnouncementFormats(savedConfiguration);
		var formats = input.ChannelFormats ?? previousFormats?.Where(format => input.Channels.Contains(format.Channel)).ToList();
		if (formats == null)
			return Serialize(input.AudienceDefinition);
		ValidateAnnouncementFormatSelection(input.Channels, formats);
		var values = new AnnouncementFormatValues(input.Title, AnnouncementFormatRenderer.PlainMessage(input.Body),
			NormalizeAnnouncementLink(input.LinkUrl), input.ScheduledAt, input.DueAt, "Aarav Shah", AnnouncementSchoolTimeZone,
			Personalization: AnnouncementFormatRenderer.ValidationFields, HasDocuments: input.Attachments.Count > 0);
		ValidateRenderedAnnouncementFormats(input.Channels, formats, values, requireContent: false);

		// The existing campaign JSON document stores announcement-specific composition options.
		// The audience resolver continues reading its original properties.
		var document = JsonSerializer.SerializeToNode(input.AudienceDefinition, JsonOptions)!.AsObject();
		document[AnnouncementFormatsKey] = JsonSerializer.SerializeToNode(formats, JsonOptions);
		return document.ToJsonString(JsonOptions);
	}

	private static void ValidateRenderedAnnouncementFormats(IEnumerable<CommunicationChannelType> channels,
		List<AnnouncementChannelFormatDto> formats, AnnouncementFormatValues values, bool requireContent)
	{
		var errors = channels.Select(channel => AnnouncementFormatRenderer.Render(channel,
			formats.Find(format => format.Channel == channel), values, preview: false, requireContent))
			.SelectMany(result => result.Errors.Select(error => new ValidationResult(error,
				[$"channelFormats.{(int)result.Channel}"]))).ToList();
		if (errors.Count > 0)
			throw new AbpValidationException("Check announcement channel formats.", errors);
	}

	private static List<AnnouncementChannelFormatDto>? ReadAnnouncementFormats(string configuration)
	{
		if (string.IsNullOrWhiteSpace(configuration))
			return null;
		using var document = JsonDocument.Parse(configuration);
		return document.RootElement.ValueKind == JsonValueKind.Object &&
			document.RootElement.TryGetProperty(AnnouncementFormatsKey, out var formats)
			? formats.Deserialize<List<AnnouncementChannelFormatDto>>(JsonOptions) : null;
	}

	private async Task<IReadOnlyList<FileDownloadResult>> LoadAnnouncementEmailDocumentsAsync(
		IReadOnlyList<CommunicationAttachmentDto> attachments)
	{
		if (attachments.Count == 0) return [];
		const string storedFilePrefix = "/api/files/";
		var files = LazyServiceProvider.LazyGetRequiredService<IFileStorageAppService>();
		var documents = new List<FileDownloadResult>(attachments.Count);
		foreach (var attachment in attachments)
		{
			if (attachment?.Url?.StartsWith(storedFilePrefix, StringComparison.Ordinal) != true ||
				string.IsNullOrWhiteSpace(attachment.Name) || attachment.Name.Any(character => char.IsControl(character) || character is '/' or '\\'))
				throw new BusinessException("Communication:AnnouncementAttachmentInvalid");
			var fileName = Uri.UnescapeDataString(attachment.Url[storedFilePrefix.Length..]);
			if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains("..", StringComparison.Ordinal) ||
				fileName.Any(character => character is '/' or '\\' or '?' or '#' || char.IsControl(character)))
				throw new BusinessException("Communication:AnnouncementAttachmentInvalid");
			var file = await files.GetAsync(fileName);
			if (file.Content.Length is 0 or > 5 * 1024 * 1024)
				throw new BusinessException("Communication:AnnouncementAttachmentInvalid");
			documents.Add(file with { FileName = attachment.Name });
		}
		return documents;
	}
}
