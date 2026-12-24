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
		if (run.RowCount > HrReportingEngine.MaximumPopulation)
			throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);

		const int size = HrReportingEngine.StoredPageSize;
		const int batchSize = 10;
		var query = (await pages.GetQueryableAsync()).Where(x => x.RunId == run.Id);
		var end = run.RowCount;
		if (lastPage is int last)
		{
			query = query.Where(x => x.PageNumber <= last);
			end = (int)Math.Min(end, ((long)last + 1) * size);
		}
		var next = firstPage;
		var remaining = Math.Max(0, end - firstPage * size);
		while (true)
		{
			var batch = await executor.ToListAsync(query.Where(x => x.PageNumber >= next)
				.OrderBy(x => x.PageNumber).Take(batchSize).Select(x => new { x.PageNumber, x.RowsJson }));
			foreach (var page in batch)
			{
				if (remaining == 0 || page.PageNumber != next) throw Incomplete();
				var rows = JsonSerializer.Deserialize<List<Dictionary<string, object?>>>(page.RowsJson, HrReportingEngine.Json);
				if (rows == null || rows.Count != Math.Min(remaining, size)) throw Incomplete();
				next++;
				remaining -= rows.Count;
				yield return rows;
			}
			if (batch.Count < batchSize) break;
		}
		if (remaining != 0) throw Incomplete();

		static BusinessException Incomplete() => HrReportingEngine.Invalid("The saved report is incomplete. Generate a new report.");
	}
}
