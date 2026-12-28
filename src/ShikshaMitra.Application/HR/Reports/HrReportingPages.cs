using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Reports;

internal static class HrReportingPages
{
	internal const int BatchSize = 10;

	internal static async Task<int> StageAsync(HrReportRun run, IAsyncEnumerable<Dictionary<string, object?>> rows,
		IHrReportPageWriter writer, Func<Task> ensureActive)
	{
		var batch = new List<HrReportRunPage>(BatchSize);
		var chunk = new List<Dictionary<string, object?>>(HrReportingEngine.StoredPageSize);
		var count = 0;
		var number = 0;
		await foreach (var row in rows)
		{
			chunk.Add(row);
			count++;
			if (chunk.Count == HrReportingEngine.StoredPageSize) AddPage();
			if (batch.Count == BatchSize) await FlushAsync();
		}
		if (chunk.Count > 0) AddPage();
		if (batch.Count > 0) await FlushAsync();
		return count;

		void AddPage()
		{
			batch.Add(new HrReportRunPage(Guid.NewGuid(), run.TenantId, run.Id, number++,
				JsonSerializer.Serialize(chunk, HrReportingEngine.Json), run.ExpiresAt));
			chunk.Clear();
		}

		async Task FlushAsync()
		{
			await ensureActive();
			await writer.WriteBatchAsync(batch);
			batch.Clear();
		}
	}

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

	// XLSX consumes one page before advancing. Parse once per page instead of allocating
	// a separate JsonDocument for every object-typed cell in the general reader.
	internal static async IAsyncEnumerable<List<Dictionary<string, object?>>> WorkbookPagesAsync(
		HrReportRun run, IRepository<HrReportRunPage, Guid> pages, IAsyncQueryableExecuter executor)
	{
		// The writer finishes each page before MoveNextAsync. Reuse only within this enumeration.
		var page = new List<Dictionary<string, object?>>();
		var names = new List<string>();
		await foreach (var (_, rows) in JsonPagesAsync(run, pages, executor))
		{
			var index = 0;
			foreach (var row in rows.EnumerateArray())
			{
				if (index == page.Count) page.Add(new(row.GetPropertyCount(), StringComparer.Ordinal));
				var cells = page[index++];
				cells.Clear();
				var column = 0;
				foreach (var property in row.EnumerateObject())
				{
					// Avoid decoding repeated keys, but allow sparse rows and different column orders.
					if (column == names.Count) names.Add(property.Name);
					var name = names[column++];
					cells[property.NameEquals(name) ? name : property.Name] =
						property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.ToString();
				}
			}
			if (index < page.Count) page.RemoveRange(index, page.Count - index);
			yield return page;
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
				.OrderBy(x => x.PageNumber).Take(BatchSize).Select(x => new { x.PageNumber, x.RowsJson }));
			foreach (var page in batch)
			{
				if (seen == expected || page.PageNumber != (selectedPages?[seen] ?? next)) throw Incomplete();
				next = page.PageNumber + 1;
				seen++;
				yield return (page.PageNumber, page.RowsJson, Math.Min(size, run.RowCount - page.PageNumber * size));
			}
			if (batch.Count < BatchSize) break;
		}
		if (seen != expected) throw Incomplete();
	}

	private static BusinessException Incomplete() => HrReportingEngine.Invalid("The saved report is incomplete. Generate a new report.");
}
