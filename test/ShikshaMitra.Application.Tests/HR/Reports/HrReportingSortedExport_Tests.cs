using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Reports;

public class HrReportingSortedExport_Tests
{
	private const int Count = 70001; // More than 16 runs, including a partial last run.

	[Theory]
	[InlineData(Count, 0)]
	[InlineData(3000, 2048)]
	public async Task Sorted_export_projects_on_demand_and_preserves_typed_order_and_ties(int count, int padding)
	{
		var projected = 0;
		var indices = new List<int>();
		await foreach (var row in Query().ProjectExportAsync(Pages(count, padding), item =>
		{
			projected++;
			return new() { ["index"] = item.GetProperty("index").GetInt32() };
		}, () => Task.CompletedTask))
		{
			indices.Add((int)row["index"]!);
			if (indices.Count == 1) projected.ShouldBe(1);
		}
		indices.ShouldBe(Enumerable.Range(0, count).OrderByDescending(Amount).ThenBy(i => i % 2));
	}

	private static decimal? Amount(int i) => i % 17 == 0 ? null : i % 103 / 4m;

	private static HrReportingTableQuery Query() => new(new()
	{
		Sorts = [new() { Column = "amount", Direction = "desc" }, new() { Column = "team", Direction = "asc" }]
	}, [HrReportingCatalogue.Field("amount", "Amount", "money"), HrReportingCatalogue.Field("team", "Team", "string")], "Asia/Kolkata");

	private static async IAsyncEnumerable<(int Number, JsonElement Rows)> Pages(int count, int padding)
	{
		var hidden = new string('x', padding);
		foreach (var batch in Enumerable.Range(0, count).Chunk(200))
		{
			await Task.Yield();
			using var document = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(batch.Select(i => new
			{
				index = i, amount = Amount(i), team = i % 2 == 1 ? "B" : i % 4 == 0 ? "a" : "A", hidden
			})));
			yield return (batch[0] / 200, document.RootElement);
		}
	}
}
