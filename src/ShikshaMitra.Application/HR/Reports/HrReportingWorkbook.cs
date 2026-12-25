using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using ClosedXML.Excel;

namespace ShikshaMitra.HR.Reports;

internal sealed partial class HrReportingWorkbook(XmlWriter sheet, HrWorkbookStrings escapedStrings, HrWorkbookBuffer output)
{
	private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
	private const int Header = 5;
	private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

	internal static async Task<long> WriteAsync(Func<ReadOnlyMemory<byte>, Task> write, HrReportingResult report, string name, string context, string timezone,
		bool reviewSheet, IEnumerable<string> details, IAsyncEnumerable<List<Dictionary<string, object?>>>? pages)
	{
		using var data = new HrWorkbookBuffer(write);
		using (var archive = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
		{
			WritePackage(archive);
			using var escaped = new HrWorkbookStrings();
			using (var writer = Worksheet(archive, 1))
				await new HrReportingWorkbook(writer, escaped, data).WriteReportAsync(report, name, context, timezone, reviewSheet, pages);
			using (var writer = Worksheet(archive, 2))
				new HrReportingWorkbook(writer, escaped, data).WriteDetails(details);
			await WriteEscapedStringsAsync(archive, escaped, data);
		}
		await data.CompleteAsync();
		return data.Length;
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

	private async Task WriteReportAsync(HrReportingResult report, string name, string context, string timezone,
		bool reviewSheet, IAsyncEnumerable<List<Dictionary<string, object?>>>? pages)
	{
		await using var iterator = pages?.GetAsyncEnumerator();
		var rows = iterator == null ? report.Rows : await iterator.MoveNextAsync() ? iterator.Current : [];
		var written = 0;
		var columns = report.Columns;
		var zone = TimeZoneInfo.FindSystemTimeZoneById(timezone);
		sheet.WriteStartElement("worksheet", Ns);
		WriteView(columns.Count);
		if (columns.Count > 0)
		{
			sheet.WriteStartElement("cols", Ns);
			for (var i = 0; i < columns.Count; i++)
				WriteColumn(i + 1, SampleWidth(rows, columns[i]));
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

		while (rows.Count > 0)
		{
			foreach (var row in rows)
			{
				sheet.WriteStartElement("row", Ns);
				foreach (var field in columns)
				{
					var wrap = reviewSheet && field.Id is "earningBreakdown" or "deductionBreakdown";
					WriteCell(field.Type, HrReportingDocumentWriter.Scalar(row.GetValueOrDefault(field.Id)), zone, wrap);
				}
				sheet.WriteEndElement();
				if (output.HasBlock) await output.DrainAsync();
			}
			written += rows.Count;
			if (iterator == null || !await iterator.MoveNextAsync()) break;
			rows = iterator.Current;
		}
		if (report.Totals.Count > 0) WriteTotals(report);
		sheet.WriteEndElement();
		if (columns.Count > 0)
		{
			sheet.WriteStartElement("autoFilter", Ns);
			sheet.WriteAttributeString("ref", $"A{Header}:{XLHelper.GetColumnLetterFromNumber(columns.Count)}{Header + written}");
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

	private static int SampleWidth(List<Dictionary<string, object?>> rows, HrReportFieldDto field)
	{
		var width = field.Type switch { "datetime" => 22, "date" => 15, _ => 12 };
		width = Math.Max(width, field.Label.Length + 5);
		foreach (var row in rows.Take(195))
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
}
