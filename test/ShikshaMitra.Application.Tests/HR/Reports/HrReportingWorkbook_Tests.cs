using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.Json;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Reports;

public class HrReportingWorkbook_Tests
{
	internal static async Task<byte[]> WorkbookAsync(HrReportRun run, HrReportingResult result)
	{
		using var data = new MemoryStream();
		var count = await HrReportingDocumentWriter.ExcelAsync(run, result, block => data.WriteAsync(block).AsTask());
		count.ShouldBe(data.Length);
		return data.ToArray();
	}

	[Fact]
	public async Task Large_workbook_reads_back_after_crossing_multiple_buffer_boundaries()
	{
		var random = new Random(42);
		var report = new HrReportingResult
		{
			Columns = [HrReportingCatalogue.Field("name", "Name", "string")]
		};
		for (var i = 0; i < 100; i++)
		{
			var bytes = new byte[8192];
			random.NextBytes(bytes);
			report.Rows.Add(new() { ["name"] = Convert.ToBase64String(bytes) });
		}

		using var data = new MemoryStream();
		var blocks = new List<int>();
		var completed = false;
		async IAsyncEnumerable<List<Dictionary<string, object?>>> Pages()
		{
			foreach (var page in report.Rows.Chunk(10))
			{
				await Task.Yield();
				yield return [.. page];
			}
			completed = true;
		}

		var length = await HrReportingDocumentWriter.ExcelAsync(ReviewRun(), report, async block =>
		{
			if (blocks.Count == 0) completed.ShouldBeFalse();
			blocks.Add(block.Length);
			await data.WriteAsync(block);
		}, Pages());
		length.ShouldBe(data.Length);
		blocks.Count.ShouldBeGreaterThan(2);
		blocks.SkipLast(1).ShouldAllBe(x => x == HrWorkbookBuffer.BlockSize);
		blocks.Last().ShouldBeInRange(1, HrWorkbookBuffer.BlockSize);
		data.Position = 0;
		data.Length.ShouldBeGreaterThan(512L * 1024);
		using var workbook = new XLWorkbook(data);
		var sheet = workbook.Worksheet("Report");
		for (var i = 0; i < report.Rows.Count; i++)
			sheet.Cell(i + 6, 1).GetString().ShouldBe((string)report.Rows[i]["name"]!);
	}

	[Fact]
	public async Task Review_export_wraps_payroll_lines_and_never_converts_formula_like_fallbacks()
	{
		var report = new HrReportingResult
		{
			Columns = [
				HrReportingCatalogue.Field("earningBreakdown", "Earnings", "text"),
				HrReportingCatalogue.Field("salary", "Salary", "money"),
				HrReportingCatalogue.Field("deductionBreakdown", "Deductions", "text")
			],
			Rows = [new()
			{
				["earningBreakdown"] = "Base 900\nBonus 100",
				["salary"] = "=10+90",
				["deductionBreakdown"] = "Tax 30\nOther 10"
			}]
		};
		using var data = new MemoryStream(await WorkbookAsync(ReviewRun(), report));
		using var workbook = new XLWorkbook(data);
		var sheet = workbook.Worksheet("Report");
		sheet.Cell("A6").Style.Alignment.WrapText.ShouldBeTrue();
		sheet.Cell("C6").Style.Alignment.WrapText.ShouldBeTrue();
		sheet.Cell("B6").HasFormula.ShouldBeFalse();
		sheet.Cell("B6").GetString().ShouldBe("=10+90");
	}

	[Fact]
	public async Task Oversized_text_fails_instead_of_truncating_the_export()
	{
		var report = new HrReportingResult
		{
			Columns = [HrReportingCatalogue.Field("name", "Name", "string")],
			Rows = [new() { ["name"] = new string('x', 32768) }]
		};
		await Should.ThrowAsync<Volo.Abp.BusinessException>(() => WorkbookAsync(ReviewRun(), report));
	}

	[Fact]
	public async Task Download_follows_client_demand_and_rejects_truncated_blocks()
	{
		var requests = new List<int>();
		const int size = HrWorkbookBuffer.BlockSize;
		await using var stream = new HrWorkbookDownload(size + 2, (index, _) =>
		{
			requests.Add(index);
			return Task.FromResult<Stream>(new MemoryStream(new byte[index == 0 ? size : 1]));
		});
		await stream.OpenFirstAsync();
		var buffer = new byte[size];
		(await stream.ReadAsync(buffer)).ShouldBe(size);
		requests.ShouldBe(new[] { 0 });
		await Should.ThrowAsync<OperationCanceledException>(async () =>
			await stream.ReadAsync(buffer, new CancellationToken(true)));
		requests.Count.ShouldBe(1);
		await Should.ThrowAsync<InvalidDataException>(async () => await stream.ReadAsync(buffer));
		requests.ShouldBe(new[] { 0, 1 });
	}

	[Fact]
	public async Task Shared_strings_round_trip_after_protected_spill()
	{
		var report = new HrReportingResult { Columns = [HrReportingCatalogue.Field("name", "Name", "string")] };
		for (var n = 0; n < 20; n++)
			report.Rows.Add(new() { ["name"] = n + "_x0041_" + new string('a', 8192) });
		using var data = new MemoryStream(await WorkbookAsync(ReviewRun(), report));
		using var book = new XLWorkbook(data);
		for (var n = 0; n < report.Rows.Count; n++)
			book.Worksheet(1).Cell(n + 6, 1).GetString().ShouldBe((string)report.Rows[n]["name"]!);
	}

	private static HrReportRun ReviewRun() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Review",
		"table-export", 1, "table:payroll-review-sheet", "{}", "{}", "{}", DateTimeOffset.UtcNow);

	[Fact]
	public async Task Export_preserves_literals_types_layout_and_totals_across_columns()
	{
		var run = new HrReportRun(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Report",
			"table-export", 1, "table:employee-table", "{}", """{"timeZone":"Asia/Kolkata"}""", "{}", DateTimeOffset.UtcNow);
		const string literal = "  =1+2 <&> _x0041_ ' \nગુજરાત  ";
		var report = new HrReportingResult
		{
			Columns = [
				HrReportingCatalogue.Field("name", "Name", "string"),
				HrReportingCatalogue.Field("valid", "Valid", "boolean"),
				HrReportingCatalogue.Field("time", "Time", "datetime"),
				HrReportingCatalogue.Field("salary", "Salary", "money"),
				..Enumerable.Range(1, 23).Select(i => HrReportingCatalogue.Field($"n{i}", $"Number {i}", "number"))
			],
			Rows = [new Dictionary<string, object?>
			{
				["name"] = literal, ["valid"] = false,
				["time"] = JsonSerializer.SerializeToElement("2026-01-01T20:00:00Z"),
				["salary"] = 987.65m, ["n23"] = 42
			}],
			Totals = new() { ["salary"] = 987.65m },
			Warnings = ["Check balances"]
		};
		using var data = new MemoryStream(await WorkbookAsync(run, report));
		using (var document = SpreadsheetDocument.Open(data, false))
			new OpenXmlValidator().Validate(document).Select(e => e.Description).ShouldBeEmpty();
		data.Position = 0;
		using var workbook = new XLWorkbook(data);
		var sheet = workbook.Worksheet("Report");
		sheet.Cell("A6").HasFormula.ShouldBeFalse();
		sheet.Cell("A6").GetString().ShouldBe(literal);
		sheet.Cell("B6").GetBoolean().ShouldBeFalse();
		sheet.Cell("C6").GetDateTime().ShouldBe(new DateTime(2026, 1, 2, 1, 30, 0));
		sheet.Cell("D6").GetValue<decimal>().ShouldBe(987.65m);
		sheet.Cell("D6").Style.NumberFormat.Format.ShouldBe("#,##0.00");
		sheet.Cell("AA6").GetDouble().ShouldBe(42);
		sheet.Cell("A8").GetString().ShouldBe("Totals (available values)");
		sheet.Cell("D8").GetValue<decimal>().ShouldBe(987.65m);
		sheet.AutoFilter.Range.RangeAddress.LastAddress.ColumnNumber.ShouldBe(27);
		sheet.AutoFilter.Range.RangeAddress.LastAddress.RowNumber.ShouldBe(6);
		sheet.SheetView.SplitRow.ShouldBe(5);
		sheet.SheetView.SplitColumn.ShouldBe(2);
		workbook.Worksheet("Report details").Cell("A9").GetString().ShouldBe("Check balances");
	}
}
