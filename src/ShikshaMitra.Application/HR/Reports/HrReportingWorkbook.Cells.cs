using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;

namespace ShikshaMitra.HR.Reports;

internal sealed partial class HrReportingWorkbook
{
	private void WriteCell(string type, string? value, TimeZoneInfo zone, bool wrap)
	{
		switch (type)
		{
			case "money" or "number" when decimal.TryParse(value, NumberStyles.Number, Invariant, out var number):
				Value(number.ToString(Invariant), type == "money" ? "2" : "3");
				break;
			case "date" when DateOnly.TryParse(value, Invariant, DateTimeStyles.None, out var date):
				Date(date.ToDateTime(TimeOnly.MinValue), "4");
				break;
			case "datetime" when DateTimeOffset.TryParse(value, Invariant, DateTimeStyles.AssumeUniversal, out var instant):
				Date(TimeZoneInfo.ConvertTime(instant, zone).DateTime, "5");
				break;
			case "boolean" when bool.TryParse(value, out var flag):
				Value(flag ? "1" : "0", "0", "b");
				break;
			default:
				Text(value ?? "Unavailable", wrap ? "6" : "0");
				break;
		}
	}

	private void Date(DateTime date, string style)
	{
		// Excel counts a fictitious leap day after 28 February 1900.
		var serial = date.ToOADate();
		Value((serial < 61 ? serial - 1 : serial).ToString("R", Invariant), style);
	}

	private void Value(string value, string style, string type = "n")
	{
		sheet.WriteStartElement("c", Ns);
		sheet.WriteAttributeString("t", type);
		sheet.WriteAttributeString("s", style);
		sheet.WriteElementString("v", Ns, value);
		sheet.WriteEndElement();
	}

	private void TextRow(string value)
	{
		sheet.WriteStartElement("row", Ns);
		Text(value);
		sheet.WriteEndElement();
	}

	private void Text(string value, string style = "0")
	{
		if (value.Length > 32_767) throw HrReportingEngine.Invalid("An Excel cell exceeds 32,767 characters. Narrow the report.");
		// Readers differ in their support for SpreadsheetML escapes in inline strings.
		// Reserve the shared string table for values that actually require escaping.
		if (EscapeSequence().IsMatch(value))
		{
			Value(escapedStrings.Count.ToString(Invariant), style, "s");
			escapedStrings.Add(value);
			return;
		}
		sheet.WriteStartElement("c", Ns);
		sheet.WriteAttributeString("t", "inlineStr");
		sheet.WriteAttributeString("s", style);
		sheet.WriteStartElement("is", Ns);
		sheet.WriteStartElement("t", Ns);
		sheet.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
		sheet.WriteString(value);
		sheet.WriteEndElement();
		sheet.WriteEndElement();
		sheet.WriteEndElement();
	}

	private static void WriteEscapedStrings(ZipArchive archive, List<string> escaped)
	{
		using var output = archive.CreateEntry("xl/sharedStrings.xml", CompressionLevel.Fastest).Open();
		using var writer = XmlWriter.Create(output, new XmlWriterSettings { NewLineHandling = NewLineHandling.Entitize });
		writer.WriteStartElement("sst", Ns);
		foreach (var text in escaped)
		{
			writer.WriteStartElement("si", Ns);
			writer.WriteStartElement("t", Ns);
			writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
			writer.WriteString(EscapeSequence().Replace(text, m => $"_x{(int)m.Value[0]:X4}_"));
			writer.WriteEndElement();
			writer.WriteEndElement();
		}
		writer.WriteEndElement();
	}

	[GeneratedRegex(@"_(?=x[0-9a-fA-F]{4}_)|[\x00-\x08\x0B\x0C\x0E-\x1F]")]
	private static partial Regex EscapeSequence();
}
