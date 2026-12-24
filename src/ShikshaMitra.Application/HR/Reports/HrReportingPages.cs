using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Reports;

internal static class HrReportingPages
{
	// Project payloads so EF does not track all saved pages while rendering a large file.
	internal static async IAsyncEnumerable<List<Dictionary<string, object?>>> ReadAsync(
		HrReportRun run, IRepository<HrReportRunPage, Guid> pages, IAsyncQueryableExecuter executor,
		int firstPage = 0, int? lastPage = null)
	{
		await foreach (var page in PayloadsAsync(run, pages, executor, firstPage, lastPage))
		{
			var rows = JsonSerializer.Deserialize<List<Dictionary<string, object?>>>(page.Json, HrReportingEngine.Json);
			if (rows == null || rows.Count != page.Count) throw Incomplete();
			yield return rows;
		}
	}

	internal static async IAsyncEnumerable<(int Number, JsonElement Rows)> JsonPagesAsync(
		HrReportRun run, IRepository<HrReportRunPage, Guid> pages, IAsyncQueryableExecuter executor,
		int[]? selectedPages = null)
	{
		await foreach (var page in PayloadsAsync(run, pages, executor, 0, null, selectedPages))
		{
			// Only the current chunk stays live. Callers must copy any rows they keep.
			using var document = JsonDocument.Parse(page.Json);
			var rows = document.RootElement;
			if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != page.Count) throw Incomplete();
			yield return (page.Number, rows);
		}
	}

	private static async IAsyncEnumerable<(int Number, string Json, int Count)> PayloadsAsync(
		HrReportRun run, IRepository<HrReportRunPage, Guid> pages, IAsyncQueryableExecuter executor,
		int firstPage, int? lastPage, int[]? selectedPages = null)
	{
		if (run.RowCount > HrReportingEngine.MaximumPopulation)
			throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);

		const int size = HrReportingEngine.StoredPageSize;
		const int batchSize = 10;
		var query = (await pages.GetQueryableAsync()).Where(x => x.RunId == run.Id);
		var end = (run.RowCount + size - 1) / size;
		if (selectedPages != null)
			query = query.Where(x => Enumerable.Contains(selectedPages, x.PageNumber));
		if (lastPage is int last)
		{
			query = query.Where(x => x.PageNumber <= last);
			end = Math.Min(end, last + 1);
		}
		var next = firstPage;
		var expected = selectedPages?.Length ?? Math.Max(0, end - firstPage);
		var seen = 0;
		while (true)
		{
			var batch = await executor.ToListAsync(query.Where(x => x.PageNumber >= next)
				.OrderBy(x => x.PageNumber).Take(batchSize).Select(x => new { x.PageNumber, x.RowsJson }));
			foreach (var page in batch)
			{
				if (seen == expected || page.PageNumber != (selectedPages?[seen] ?? next)) throw Incomplete();
				next = page.PageNumber + 1;
				seen++;
				yield return (page.PageNumber, page.RowsJson, Math.Min(size, run.RowCount - page.PageNumber * size));
			}
			if (batch.Count < batchSize) break;
		}
		if (seen != expected) throw Incomplete();
	}

	private static BusinessException Incomplete() => HrReportingEngine.Invalid("The saved report is incomplete. Generate a new report.");
}
