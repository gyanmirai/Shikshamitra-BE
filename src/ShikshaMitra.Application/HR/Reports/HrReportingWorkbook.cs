using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using ClosedXML.Excel;

namespace ShikshaMitra.HR.Reports;

// Write worksheet XML directly into the compressed package. Only the captured rows and
// final file need to be retained, without a second workbook-sized object graph.
internal sealed partial class HrReportingWorkbook(XmlWriter sheet, List<string> escapedStrings)
{
	private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
	private const int Header = 5;
	private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

	internal static byte[] Write(HrReportingResult report, string name, string context, string timezone,
		bool reviewSheet, IEnumerable<string> details)
	{
		using var data = new MemoryStream();
		using (var archive = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
		{
			WritePackage(archive);
			var escaped = new List<string>();
			using (var writer = Worksheet(archive, 1))
				new HrReportingWorkbook(writer, escaped).WriteReport(report, name, context, timezone, reviewSheet);
			using (var writer = Worksheet(archive, 2))
				new HrReportingWorkbook(writer, escaped).WriteDetails(details);
			WriteEscapedStrings(archive, escaped);
		}
		return data.ToArray();
	}

	private static XmlWriter Worksheet(ZipArchive archive, int index) =>
		XmlWriter.Create(archive.CreateEntry($"xl/worksheets/sheet{index}.xml", CompressionLevel.Fastest).Open(),
			new XmlWriterSettings { CloseOutput = true, Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize });

	private void WriteDetails(IEnumerable<string> details)
	{
		sheet.WriteStartElement("worksheet", Ns);
		sheet.WriteStartElement("cols", Ns);
		WriteColumn(1, 100);
		sheet.WriteEndElement();
		sheet.WriteStartElement("sheetData", Ns);
		foreach (var line in details) TextRow(line);
		sheet.WriteEndElement();
		sheet.WriteEndElement();
	}

	private void WriteReport(HrReportingResult report, string name, string context, string timezone, bool reviewSheet)
	{
		var columns = report.Columns;
		var zone = TimeZoneInfo.FindSystemTimeZoneById(timezone);
		sheet.WriteStartElement("worksheet", Ns);
		WriteView(columns.Count);
		if (columns.Count > 0)
		{
			sheet.WriteStartElement("cols", Ns);
			for (var i = 0; i < columns.Count; i++)
				WriteColumn(i + 1, SampleWidth(report, columns[i]));
			sheet.WriteEndElement();
		}
		sheet.WriteStartElement("sheetData", Ns);
		TextRow(report.SchoolName);
		TextRow(name);
		TextRow(context);
		sheet.WriteElementString("row", Ns, "");
		sheet.WriteStartElement("row", Ns);
		foreach (var column in columns) Text(column.Label, "1");
		sheet.WriteEndElement();

		foreach (var row in report.Rows)
		{
			sheet.WriteStartElement("row", Ns);
			foreach (var field in columns)
			{
				var wrap = reviewSheet && field.Id is "earningBreakdown" or "deductionBreakdown";
				WriteCell(field.Type, HrReportingDocumentWriter.Scalar(row.GetValueOrDefault(field.Id)), zone, wrap);
			}
			sheet.WriteEndElement();
		}
		if (report.Totals.Count > 0) WriteTotals(report);
		sheet.WriteEndElement();
		if (columns.Count > 0)
		{
			sheet.WriteStartElement("autoFilter", Ns);
			sheet.WriteAttributeString("ref", $"A{Header}:{XLHelper.GetColumnLetterFromNumber(columns.Count)}{Header + report.Rows.Count}");
			sheet.WriteEndElement();
		}
		sheet.WriteEndElement();
	}

	private void WriteView(int columns)
	{
		var frozen = Math.Min(columns, 2);
		sheet.WriteStartElement("sheetViews", Ns);
		sheet.WriteStartElement("sheetView", Ns);
		sheet.WriteAttributeString("workbookViewId", "0");
		sheet.WriteStartElement("pane", Ns);
		sheet.WriteAttributeString("state", "frozen");
		sheet.WriteAttributeString("xSplit", frozen.ToString(Invariant));
		sheet.WriteAttributeString("ySplit", Header.ToString(Invariant));
		sheet.WriteAttributeString("topLeftCell", $"{XLHelper.GetColumnLetterFromNumber(frozen + 1)}{Header + 1}");
		sheet.WriteAttributeString("activePane", frozen == 0 ? "bottomLeft" : "bottomRight");
		sheet.WriteEndElement();
		sheet.WriteEndElement();
		sheet.WriteEndElement();
	}

	private static int SampleWidth(HrReportingResult report, HrReportFieldDto field)
	{
		var width = field.Type switch { "datetime" => 22, "date" => 15, _ => 12 };
		width = Math.Max(width, field.Label.Length + 5);
		foreach (var row in report.Rows.Take(195))
		{
			var text = HrReportingDocumentWriter.Scalar(row.GetValueOrDefault(field.Id));
			width = Math.Max(width, (text?.Length ?? 0) + 3);
			if (width >= 40) break;
		}
		return Math.Min(width, 40);
	}

	private void WriteColumn(int number, int width)
	{
		sheet.WriteStartElement("col", Ns);
		sheet.WriteAttributeString("min", number.ToString(Invariant));
		sheet.WriteAttributeString("max", number.ToString(Invariant));
		sheet.WriteAttributeString("width", width.ToString(Invariant));
		sheet.WriteAttributeString("customWidth", "1");
		sheet.WriteEndElement();
	}

	private void WriteTotals(HrReportingResult report)
	{
		sheet.WriteElementString("row", Ns, "");
		sheet.WriteStartElement("row", Ns);
		var label = report.Columns.FindIndex(field => field.Type is "string" or "text");
		for (var i = 0; i < report.Columns.Count; i++)
		{
			var key = report.Columns[i].Id;
			if (report.Totals.TryGetValue(key, out var total) && total.HasValue)
				Value(total.Value.ToString(Invariant), "0");
			else if (i == label && !report.Totals.ContainsKey(key))
				Text("Totals (available values)");
			else
				sheet.WriteElementString("c", Ns, "");
		}
		sheet.WriteEndElement();
	}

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
