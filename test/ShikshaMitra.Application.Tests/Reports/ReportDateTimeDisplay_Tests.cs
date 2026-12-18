using System.Collections.Generic;
using ShikshaMitra.Common;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Reports;

public class ReportDateTimeDisplay_Tests
{
	[Theory]
	[InlineData("Assignment as of", "2026-12-18", "18-12-2026")]
	[InlineData("Expected arrival", "07:45", "7:45 AM")]
	[InlineData("Planned end", "16:30", "4:30 PM")]
	[InlineData("Started at", "2026-12-18 16:30", "18-12-2026 4:30 PM")]
	[InlineData("Next follow-up", "2026-12-18 00:00", "18-12-2026 12:00 AM")]
	[InlineData("Closing date", "2026-12-17 to 2026-12-18", "17-12-2026 to 18-12-2026")]
	[InlineData("Last UDISE export", "2026-12-18T17:05:00.0000000+05:30", "18-12-2026 5:05 PM +05:30")]
	[InlineData("Date", "2026-12-18T00:12:00.0000000Z", "18-12-2026 12:12 AM +00:00")]
	[InlineData("Requested", "2026-12-18T16:30:00.0000000", "18-12-2026 4:30 PM")]
	[InlineData("Status", "2026-12-18", "2026-12-18")]
	[InlineData("Student", "07:45", "07:45")]
	[InlineData("Date", "Restricted", "Restricted")]
	[InlineData("Expiry date", null, null)]
	[InlineData("Birthday", "18 Dec", "18 Dec")]
	[InlineData("Month", "2026-12", "2026-12")]
	public void Formats_temporal_cells_without_reinterpreting_other_values(string column, string? value, string? expected) =>
		ReportDateTimeDisplay.FormatCell(column, value).ShouldBe(expected);

	[Fact]
	public void File_projection_preserves_original_report_rows_and_uses_the_detail_field_for_values()
	{
		var detail = new Dictionary<string, string?> { ["Field"] = "Date of birth", ["Value"] = "2015-03-10" };
		var note = new Dictionary<string, string?> { ["Field"] = "Name", ["Value"] = "2015-03-10" };
		var rows = ReportDateTimeDisplay.FormatRows([detail, note], [("Field", "Field"), ("Value", "Value")]);
		rows[0]["Value"].ShouldBe("10-03-2015");
		detail["Value"].ShouldBe("2015-03-10");
		rows[1]["Value"].ShouldBe("2015-03-10");

		var transport = new Dictionary<string, string?> { ["asOf"] = "2026-12-18", ["fare"] = "250.50" };
		var output = ReportDateTimeDisplay.FormatRows([transport], [("asOf", "Pricing date"), ("fare", "Recorded fare (INR)")]);
		output[0]["asOf"].ShouldBe("18-12-2026");
		output[0]["fare"].ShouldBe("250.50");
		transport["asOf"].ShouldBe("2026-12-18");
	}
}
