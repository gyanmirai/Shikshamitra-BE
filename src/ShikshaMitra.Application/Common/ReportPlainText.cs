using System;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace ShikshaMitra.Common;

internal static partial class ReportPlainText
{
	internal static string Convert(string? value)
	{
		if (string.IsNullOrEmpty(value)) return string.Empty;
		if (!value.Contains('<') || !Markup().IsMatch(value))
			return value.Contains('&') ? WebUtility.HtmlDecode(value).Replace('\u00A0', ' ') : value;

		var document = new HtmlParser().ParseDocument(value);
		var text = new StringBuilder();
		if (document.Body != null) Append(document.Body, text);
		return text.ToString().Replace('\u00A0', ' ').Trim();
	}

	private static void Append(INode node, StringBuilder text)
	{
		if (node is IText content)
		{
			text.Append(HtmlWhitespace().Replace(content.Data, " "));
			return;
		}
		if (node is not IElement element) return;
		var tag = element.LocalName;
		if (tag is "script" or "style" or "iframe" or "object" or "embed" or "template" or "svg" or "math" or "noscript") return;
		if (tag == "br")
		{
			text.Append('\n');
			return;
		}
		var block = tag is "p" or "div" or "li" or "ul" or "ol" or "blockquote" or "pre" or "tr" or "section" or
			"article" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
		if (block) LineBreak(text);
		foreach (var child in element.ChildNodes) Append(child, text);
		if (block) LineBreak(text);
		if (tag is "td" or "th") text.Append(' ');
	}

	private static void LineBreak(StringBuilder text)
	{
		while (text.Length > 0 && text[^1] == ' ') text.Length--;
		if (text.Length > 0 && text[^1] != '\n') text.Append('\n');
	}

	[GeneratedRegex(@"<!--|</?[a-zA-Z][a-zA-Z0-9:-]*(?:\s[^>]*|\s*/?)>", RegexOptions.CultureInvariant)]
	private static partial Regex Markup();

	[GeneratedRegex(@"[\t\r\n\f ]+", RegexOptions.CultureInvariant)]
	private static partial Regex HtmlWhitespace();
}
