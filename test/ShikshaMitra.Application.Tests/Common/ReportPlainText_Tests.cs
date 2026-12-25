using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ShikshaMitra.Academic.Reports;
using ShikshaMitra.Finance.Reports;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Common;

public class ReportPlainText_Tests
{
	[Theory]
	[InlineData(null, "")]
	[InlineData("Staff responsible for reviewing school communications.", "Staff responsible for reviewing school communications.")]
	[InlineData("<p>Staff responsible for reviewing school communications.</p>", "Staff responsible for reviewing school communications.")]
	[InlineData("<p><strong>Staff</strong>&nbsp;&amp; students</p><p>Review<br />meetings</p>", "Staff & students\nReview\nmeetings")]
	[InlineData("<ul><li>First</li><li>Second</li></ul>", "First\nSecond")]
	[InlineData("<p title=\"a > b\">5 &lt; 7</p><script>hidden</script>", "5 < 7")]
	[InlineData("<p><br></p>", "")]
	[InlineData("Student A & Student B; 5 < 7 > 3", "Student A & Student B; 5 < 7 > 3")]
	[InlineData("  Plain\ntext  ", "  Plain\ntext  ")]
	public void Converts_rich_text_to_readable_text(string? source, string expected) =>
		ReportPlainText.Convert(source).ShouldBe(expected);

	[Fact]
	public async Task Group_directory_exports_clean_text_and_keeps_numeric_cells()
	{
		const string description = "<p>Staff <strong>communications</strong>.</p><p>Review &amp; approve.</p>";
		var report = new FinanceReportPreviewDto
		{
			ReportType = "Group directory and member counts",
			Columns = [new() { Id = "Description", Label = "Description" }, new() { Id = "Total", Label = "Total members", Kind = "number" }],
			Rows = [new() { ["Description"] = description, ["Total"] = "3" }]
		};
		var excel = await new FinanceExcelService().GenerateReportExcelAsync(report, "Communication report");
		using var workbook = new XLWorkbook(new MemoryStream(excel));
		var sheet = workbook.Worksheet(1);
		sheet.Cell(2, 1).GetString().ShouldBe("Staff communications.\nReview & approve.");
		sheet.Cell(2, 1).Style.Alignment.WrapText.ShouldBeTrue();
		sheet.Cell(2, 2).GetDouble().ShouldBe(3);
		var pdf = await new FinancePdfService().GenerateReportPdfAsync(report);
		Encoding.ASCII.GetString(pdf, 0, 5).ShouldBe("%PDF-");
		report.Rows[0]["Description"].ShouldBe(description);
	}

	[Fact]
	public async Task Csv_exports_escape_clean_multiline_text()
	{
		var report = new AcademicReportPreviewDto
		{
			Columns = [new() { Id = "description", Label = "Description" }],
			Rows = [new() { ["description"] = "<p>Staff &amp; students</p><p>Review, approve</p>" }]
		};
		var service = new AcademicCsvService();
		const string expected = "Description\r\n\"Staff & students\nReview, approve\"";
		Encoding.UTF8.GetString(service.GenerateReportCsv(report)).TrimStart('\uFEFF').ShouldBe(expected);
		using var stream = new MemoryStream();
		(await service.WriteReportCsvAsync(report, StreamRows(report.Rows), stream)).ShouldBe(1);
		Encoding.UTF8.GetString(stream.ToArray()).ShouldBe(expected);
	}

	private static async IAsyncEnumerable<Dictionary<string, string?>> StreamRows(IEnumerable<Dictionary<string, string?>> rows)
	{
		foreach (var row in rows) yield return row;
		await Task.CompletedTask;
	}
}
