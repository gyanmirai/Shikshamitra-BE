using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;

namespace ShikshaMitra.Application.Communication;

internal sealed record AnnouncementFormatValues(string Title, string Message, string? Link,
	DateTimeOffset? PublishAt, DateTimeOffset? DueAt, string? RecipientName, TimeZoneInfo TimeZone);

internal static partial class AnnouncementFormatRenderer
{
	private const string GsmBasic = "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?¡ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";
	private const string GsmExtended = "^{}\\[~]|€\f";
	private const string ActionLink = "action_link";

	internal static AnnouncementFormatPreviewDto Render(CommunicationChannelType channel,
		AnnouncementChannelFormatDto? format, AnnouncementFormatValues values, bool preview, bool requireContent)
	{
		var defaults = channel switch
		{
			CommunicationChannelType.Email => "Hello {{recipient_name}},\n\n{{message}}\n\n{{action_link}}",
			CommunicationChannelType.Sms => "{{title}}\n{{message}}\n{{action_link}}",
			_ => "{{message}}\n{{action_link}}"
		};
		var fields = new Dictionary<string, string>
		{
			["title"] = values.Title.Trim(),
			["message"] = values.Message,
			["recipient_name"] = string.IsNullOrWhiteSpace(values.RecipientName) ? "there" : values.RecipientName,
			["publish_at"] = FormatDate(values.PublishAt, values.TimeZone, preview),
			["due_at"] = FormatDate(values.DueAt, values.TimeZone, preview),
			[ActionLink] = values.Link ?? string.Empty
		};
		// In-app document access is rendered as a separate action outside the plain-text body.
		if (channel == CommunicationChannelType.InApp)
			fields["document_link"] = string.Empty;
		var errors = new List<string>();
		if (channel == CommunicationChannelType.WhatsApp && format != null)
			errors.Add("WhatsApp uses its approved provider layout.");
		var subjectPattern = channel is CommunicationChannelType.Email or CommunicationChannelType.InApp
			? format?.Subject ?? "{{title}}" : null;
		var bodyPattern = format?.Body ?? defaults;
		if (subjectPattern != null && (subjectPattern.Length > 256 || HasHeaderControl(subjectPattern)))
			errors.Add("Use one line and at most 256 characters in the subject.");
		if (bodyPattern.Length > 12000)
			errors.Add("Use at most 12,000 characters in the body format.");
		if (format?.Subject != null && subjectPattern == null)
			errors.Add("This channel uses a message body only.");
		var subject = subjectPattern == null ? null : Substitute(subjectPattern, fields, errors).Trim();
		var body = BlankLines().Replace(Substitute(bodyPattern, fields, errors), "\n\n").Trim();
		if (requireContent && (string.IsNullOrWhiteSpace(body) || string.IsNullOrWhiteSpace(values.Message)))
			errors.Add("Enter an announcement message and a format that produces a body.");
		if (subject != null && (subject.Length > 256 || HasHeaderControl(subject)))
			errors.Add("The rendered subject must be one line and at most 256 characters.");
		if (requireContent && subject != null && subject.Length == 0)
			errors.Add("Enter a subject or title for this channel.");

		if (channel == CommunicationChannelType.Sms)
		{
			var isGsm = body.All(character => GsmBasic.Contains(character) || GsmExtended.Contains(character));
			var units = isGsm ? body.Sum(character => GsmExtended.Contains(character) ? 2 : 1) : body.Length;
			var segments = units == 0 ? 0 : units <= (isGsm ? 160 : 70) ? 1 :
				(int)Math.Ceiling(units / (isGsm ? 153d : 67d));
			return new(channel, null, body, errors.Distinct().ToList(), units, segments);
		}
		var maximum = channel switch
		{
			CommunicationChannelType.WhatsApp => 1024,
			CommunicationChannelType.InApp => NotificationInboxItem.MaximumBodyLength,
			_ => 65536
		};
		if (body.Length > maximum)
			errors.Add($"The rendered body exceeds {maximum:N0} characters.");
		return new(channel, subject, body, errors.Distinct().ToList());
	}

	internal static string PlainMessage(string message)
	{
		var document = new HtmlParser().ParseDocument(message);
		foreach (var node in document.QuerySelectorAll("script,style,iframe,object,embed,template,svg,math").ToArray())
			node.Remove();
		var text = BlockEnd().Replace(document.Body?.InnerHtml ?? string.Empty, "\n");
		return WebUtility.HtmlDecode(Tags().Replace(text, string.Empty))
			.Replace('\u00A0', ' ').Replace("\r\n", "\n").Trim();
	}

	private static string FormatDate(DateTimeOffset? instant, TimeZoneInfo timeZone, bool preview) =>
		instant.HasValue
			? TimeZoneInfo.ConvertTime(instant.Value, timeZone).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)
			: preview ? "[Time pending]" : string.Empty;

	private static string Substitute(string pattern, Dictionary<string, string> fields, List<string> errors)
	{
		var remainder = Tokens().Replace(pattern, string.Empty);
		if (remainder.Contains("{{") || remainder.Contains("}}"))
			errors.Add("A field is incomplete. Use Insert field to add it again.");
		return Tokens().Replace(pattern, match =>
		{
			var key = match.Groups[1].Value;
			if (fields.TryGetValue(key, out var value)) return value;
			errors.Add($"Unknown field: {key}.");
			return match.Value;
		});
	}

	private static bool HasHeaderControl(string subject) => subject.Any(char.IsControl);

	[GeneratedRegex(@"\{\{\s*([a-z_][a-z0-9_]*)\s*\}\}", RegexOptions.CultureInvariant)]
	private static partial Regex Tokens();
	[GeneratedRegex(@"</(?:p|li|div|h[1-6])\s*>|<br\s*/?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex BlockEnd();
	[GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
	private static partial Regex Tags();
	[GeneratedRegex(@"\n[ \t]*\n(?:[ \t]*\n)+", RegexOptions.CultureInvariant)]
	private static partial Regex BlankLines();
}
