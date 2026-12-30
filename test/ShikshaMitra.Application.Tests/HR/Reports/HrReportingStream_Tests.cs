using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Reports;

public class HrReportingStream_Tests
{
	private static HrReportDesignDto Design(string key) => HrReportingCatalogue.BuiltIns().Single(x => x.Id == "builtin:" + key).Definition;

	[Fact]
	public async Task Preview_keeps_first_fifty_but_counts_every_row_and_preserves_order_across_sort_runs()
	{
		var d = Design("salary-register");
		d.Sorts = [new() { Field = "netPay", Direction = "desc" }];
		var (result, count) = await HrReportingEngine.PreviewAsync(d, new(), Rows(20000));
		count.ShouldBe(20000);
		result.Rows.Count.ShouldBe(50);
		result.Totals["netPay"].ShouldBe(99990000m);
		result.Rows[0]["employeeCode"]!.ToString().ShouldBe("19998");
		result.Rows[1]["employeeCode"]!.ToString().ShouldBe("19999");
		result.Rows[^1]["netPay"]!.ToString().ShouldBe("9975");
	}

	[Fact]
	public async Task Summary_handles_a_full_population_without_buffering_source_rows()
	{
		var d = Design("department-payroll");
		d.Sorts = [];
		d.Summaries = [new() { Field = "netPay", Function = "avg" }, new() { Field = "netPay", Function = "sum" }];
		var (result, count) = await HrReportingEngine.PreviewAsync(d, new(), Rows(500000));
		count.ShouldBe(2);
		result.Totals["rowCount"].ShouldBe(500000m);
		result.Totals["avg_netPay"].ShouldBe(124999.5m);
		result.Totals["sum_netPay"].ShouldBe(62499750000m);
		result.Rows[0]["rowCount"].ShouldBe(250000);
	}

	[Fact]
	public async Task Cancellation_stops_the_sorted_preview()
	{
		var d = Design("salary-register");
		d.Sorts = [new() { Field = "netPay", Direction = "asc" }];
		using var stop = new CancellationTokenSource();
		await Should.ThrowAsync<OperationCanceledException>(() => HrReportingEngine.PreviewAsync(d, new(), Rows(10000, stop), stop.Token));
	}

	private static async IAsyncEnumerable<Dictionary<string, object?>> Rows(int count, CancellationTokenSource? stop = null)
	{
		await Task.Yield();
		for (var i = 0; i < count; i++)
		{
			if (i == 1025) stop?.Cancel();
			yield return new() { ["employeeCode"] = i.ToString(), ["department"] = i % 2 == 0 ? "A" : "a", ["netPay"] = (decimal)(i / 2) };
		}
	}
}
