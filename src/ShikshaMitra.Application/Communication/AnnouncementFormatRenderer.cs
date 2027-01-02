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
	DateTimeOffset? PublishAt, DateTimeOffset? DueAt, string? RecipientName, TimeZoneInfo TimeZone,
	string RecipientType = "Student", Guid? RecipientId = null,
	IReadOnlyDictionary<string, string>? Personalization = null, bool HasDocuments = false, string? DocumentLinks = null,
	RecipientPresentation? Recipient = null);

internal static partial class AnnouncementFormatRenderer
{
	private const string GsmBasic = "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?¡ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";
	private const string GsmExtended = "^{}\\[~]|€\f";
	private const string ActionLink = "action_link";
	internal static readonly IReadOnlyDictionary<string, string> StudentPreviewFields = new Dictionary<string, string>
	{
		["student_name"] = "Aarav Shah", ["student_id"] = "11111111-1111-4111-8111-111111111111",
		["student_first_name"] = "Aarav", ["student_middle_name"] = "Raj", ["student_last_name"] = "Shah",
		["student_class"] = "Class 8", ["student_division"] = "A", ["student_roll_number"] = "12",
		["student_gr_number"] = "GR-1042", ["student_house"] = "Green", ["student_board"] = "CBSE",
		["student_medium"] = "English", ["student_organization"] = "Secondary", ["student_academic_year"] = "2026-2027",
		["student_admission_date"] = "01/06/2026"
	};
	internal static readonly IReadOnlyDictionary<string, string> ValidationFields = new Dictionary<string, string>(StudentPreviewFields)
	{
		["guardian_name"] = "Raj Shah", ["guardian_relationship"] = "Father",
		["employee_name"] = "Riya Mehta", ["employee_id"] = "22222222-2222-4222-8222-222222222222",
		["employee_code"] = "EMP-208", ["employee_first_name"] = "Riya", ["employee_middle_name"] = "Amit",
		["employee_last_name"] = "Mehta", ["employee_short_name"] = "Riya", ["employee_department"] = "Academics",
		["employee_designation"] = "Teacher", ["employee_group"] = "Teaching", ["employee_role"] = "Teacher",
		["employee_shift"] = "Full day", ["employee_joining_date"] = "01/06/2022", ["employee_qualification"] = "B.Ed.",
		["employee_status"] = "Active", ["employee_organization"] = "Secondary"
	};

	internal static bool UsesRecipientFields(IEnumerable<AnnouncementChannelFormatDto> formats) => formats.Any(format =>
		Tokens().Matches((format.Subject ?? "") + "\n" + format.Body).Any(match => ValidationFields.ContainsKey(match.Groups[1].Value)));

	internal static HashSet<string> ReferencedRecipientFields(IEnumerable<AnnouncementChannelFormatDto> formats) => formats
		.SelectMany(format => Tokens().Matches((format.Subject ?? "") + "\n" + format.Body))
		.Select(match => match.Groups[1].Value).Where(ValidationFields.ContainsKey).ToHashSet();

	internal static bool UsesDocumentField(string? body) => body != null &&
		Tokens().Matches(body).Any(match => match.Groups[1].Value == "document_link");

	internal static AnnouncementFormatPreviewDto Render(CommunicationChannelType channel,
		AnnouncementChannelFormatDto? format, AnnouncementFormatValues values, bool preview, bool requireContent)
	{
		var defaults = channel switch
		{
			CommunicationChannelType.Email => "Dear {{recipient_name}},\n\n{{message}}\n\n{{document_link}}",
			CommunicationChannelType.InApp => "{{message}}\n{{document_link}}",
			CommunicationChannelType.Sms => "{{title}}\n{{message}}\n{{action_link}}",
			_ => "{{message}}\n{{action_link}}"
		};
		var guardian = string.Equals(values.RecipientType, "ParentGuardian", StringComparison.OrdinalIgnoreCase);
		var recipient = values.Recipient ?? RecipientPresentation.For(values.RecipientName, guardian);
		var fields = new Dictionary<string, string>
		{
			["title"] = values.Title.Trim(),
			["message"] = values.Message,
			["recipient_name"] = recipient.Name,
			["student_name"] = string.Equals(values.RecipientType, "Student", StringComparison.OrdinalIgnoreCase)
				? values.RecipientName ?? string.Empty : string.Empty,
			["student_id"] = string.Equals(values.RecipientType, "Student", StringComparison.OrdinalIgnoreCase)
				? values.RecipientId?.ToString("D") ?? string.Empty : string.Empty,
			["employee_name"] = string.Equals(values.RecipientType, "Employee", StringComparison.OrdinalIgnoreCase)
				? values.RecipientName ?? string.Empty : string.Empty,
			["employee_id"] = string.Equals(values.RecipientType, "Employee", StringComparison.OrdinalIgnoreCase)
				? values.RecipientId?.ToString("D") ?? string.Empty : string.Empty,
			["publish_at"] = FormatDate(values.PublishAt, values.TimeZone, preview),
			["due_at"] = FormatDate(values.DueAt, values.TimeZone, preview),
			[ActionLink] = values.Link ?? string.Empty
		};
		foreach (var key in ValidationFields.Keys)
			fields.TryAdd(key, string.Empty);
		if (values.Personalization != null)
			foreach (var (key, value) in values.Personalization)
				if (ValidationFields.ContainsKey(key)) fields[key] = value;
		// In-app document access is rendered as a separate action outside the plain-text body.
		if (channel == CommunicationChannelType.InApp)
			fields["document_link"] = string.Empty;
		if (channel == CommunicationChannelType.Email)
			fields["document_link"] = !string.IsNullOrWhiteSpace(values.DocumentLinks)
				? DocumentSection(values.DocumentLinks) : values.HasDocuments ? "Attachments\nSee attached documents." : string.Empty;
		var errors = new List<string>();
		if (channel == CommunicationChannelType.WhatsApp && format != null)
			errors.Add("WhatsApp uses its approved provider layout.");
		var subjectPattern = channel is CommunicationChannelType.Email or CommunicationChannelType.InApp
			? format?.Subject ?? "{{title}}" : null;
		var bodyPattern = format?.Body ?? defaults;
		if (subjectPattern != null && (subjectPattern.Length > 256 || HasHeaderControl(subjectPattern)))
			errors.Add("Use one line and at most 256 characters in the subject.");
		if (channel == CommunicationChannelType.Email && UsesDocumentField(subjectPattern))
			errors.Add("Insert the Document field in the message body.");
		if (bodyPattern.Length > 12000)
			errors.Add("Use at most 12,000 characters in the body format.");
		if (format?.Subject != null && subjectPattern == null)
			errors.Add("This channel uses a message body only.");
		var subject = subjectPattern == null ? null : Substitute(subjectPattern, fields, errors).Trim();
		if (channel == CommunicationChannelType.Email)
		{
			// Standardize the generated greeting, including previously saved default templates.
			bodyPattern = EmailGreeting().Replace(bodyPattern.TrimStart(), string.Empty, 1);
			fields["recipient_context"] = guardian ? recipient.Regarding(values.Personalization) : string.Empty;
			bodyPattern = "Dear {{recipient_name}},\n\n{{recipient_context}}\n\n" + bodyPattern;
		}
		var body = BlankLines().Replace(Substitute(bodyPattern, fields, errors), "\n\n").Trim();
		if (channel == CommunicationChannelType.Email && !UsesDocumentField(bodyPattern))
			body = AppendDocumentLinks(body, string.IsNullOrWhiteSpace(values.DocumentLinks) ? null : DocumentSection(values.DocumentLinks));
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

	internal static string? AbsoluteDocumentLink(string? origin, string relativeLink)
	{
		if (!relativeLink.StartsWith('/') || relativeLink.StartsWith("//", StringComparison.Ordinal) ||
			relativeLink.Contains('\\') || relativeLink.Any(char.IsControl) ||
			!Uri.TryCreate(origin, UriKind.Absolute, out var root) || root.Scheme is not ("http" or "https") ||
			!string.IsNullOrEmpty(root.UserInfo) || !Uri.TryCreate(root, relativeLink, out var link)) return null;
		return link.AbsoluteUri;
	}

	internal static string AppendDocumentLinks(string body, string? links) => string.IsNullOrWhiteSpace(links)
		? body : $"{body.TrimEnd()}\n\n{links}";

	internal static string DocumentSection(string links) => "Attachments\n" + links;

	internal static string DocumentLine(string name, string url) =>
		$"{name.Replace('\r', ' ').Replace('\n', ' ')}: {url}";

	// Links originate from the existing authenticated document route, never the authored message.
	internal static string EmailHtml(string body, string? documentLinks)
	{
		var encoded = WebUtility.HtmlEncode(body);
		if (!string.IsNullOrWhiteSpace(documentLinks))
		{
			var items = new List<string>();
			foreach (var line in documentLinks.Split('\n', StringSplitOptions.RemoveEmptyEntries))
			{
				var separator = line.LastIndexOf(": http", StringComparison.OrdinalIgnoreCase);
				if (separator <= 0 || !Uri.TryCreate(line[(separator + 2)..].Trim(), UriKind.Absolute, out var url) ||
					url.Scheme is not ("https" or "http") || !string.IsNullOrEmpty(url.UserInfo) ||
					url.AbsolutePath != "/api/communication/documents") continue;
				items.Add($"<li><a href=\"{WebUtility.HtmlEncode(url.AbsoluteUri)}\">{WebUtility.HtmlEncode(line[..separator])}</a></li>");
			}
			if (items.Count > 0)
			{
				var section = "<strong>Attachments</strong><ul>" + string.Concat(items) + "</ul>";
				encoded = encoded.Replace(WebUtility.HtmlEncode(DocumentSection(documentLinks)), section, StringComparison.Ordinal)
					.Replace(WebUtility.HtmlEncode(documentLinks), section, StringComparison.Ordinal);
			}
		}
		return "<div style=\"font-family:Arial,sans-serif;line-height:1.5\">" +
			encoded.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "<br>", StringComparison.Ordinal) + "</div>";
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
			errors.Add("A field is incomplete. Type @ to search and insert a field.");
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
	[GeneratedRegex(@"^(?:Hello|Dear)\s+\{\{\s*(?:recipient_name|guardian_name)\s*\}\}\s*[,!]?[ \t]*\n*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex EmailGreeting();
}
