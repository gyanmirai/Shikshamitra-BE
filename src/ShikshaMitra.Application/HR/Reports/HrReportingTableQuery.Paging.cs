using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Reports;

public sealed partial class HrReportingTableQuery
{
	private readonly record struct Rank(int Position, object?[] Keys);

	private string[] QueryColumns() => string.IsNullOrWhiteSpace(_query.Search)
		? _query.Filters.Select(x => x.Column).Concat(_query.Sorts.Select(x => x.Column)).Distinct().ToArray()
		: _fields.Keys.ToArray();

	private Rank RankRow(int index, Dictionary<string, object?> values)
	{
		var keys = new object?[_query.Sorts.Count];
		for (var i = 0; i < keys.Length; i++)
		{
			var column = _query.Sorts[i].Column;
			keys[i] = SortValue(values[column], _fields[column].Type);
		}
		return new Rank(index, keys);
	}

	internal async IAsyncEnumerable<Dictionary<string, object?>> ProjectExportAsync(
		IAsyncEnumerable<(int Number, JsonElement Rows)> pages,
		Func<JsonElement, Dictionary<string, object?>> project, Func<Task> ensureActive)
	{
		var query = QueryColumns();
		var values = new Dictionary<string, object?>(query.Length);
		var matching = new List<(Rank Key, Dictionary<string, object?> Row)>();
		await foreach (var (_, rows) in pages)
		{
			await ensureActive();
			foreach (var row in rows.EnumerateArray())
			{
				foreach (var column in query)
					values[column] = row.TryGetProperty(column, out var field) ? field : null;
				if (!Matches(values)) continue;
				if (_query.Sorts.Count == 0) yield return project(row);
				else matching.Add((RankRow(matching.Count, values), project(row)));
			}
		}
		if (matching.Count == 0) yield break;
		await ensureActive();
		matching.Sort((left, right) => Compare(left.Key, right.Key));
		for (var i = 0; i < matching.Count; i++)
		{
			yield return matching[i].Row;
			matching[i] = default;
		}
	}

	internal async Task<HrReportResultPageDto> QueryPageAsync(int population, int page, int size, int skip,
		Func<int[]?, IAsyncEnumerable<(int Number, JsonElement Rows)>> readPages)
	{
		var result = new HrReportResultPageDto { Page = page, PageSize = size };
		var sort = _query.Sorts.Count != 0;
		var columns = QueryColumns();
		var values = new Dictionary<string, object?>(columns.Length);
		// Retain only keys and captured positions. A late page can use the shorter suffix
		// because the number of matches never exceeds the size of the original capture.
		var tail = population - skip;
		var keepTail = tail < skip + size;
		var limit = Math.Min(tail, skip + size);
		var heap = new PriorityQueue<int, Rank>(Comparer<Rank>.Create((left, right) =>
			keepTail ? Compare(left, right) : Compare(right, left)));
		var position = 0;
		await foreach (var (_, rows) in readPages(null))
		{
			foreach (var row in rows.EnumerateArray())
			{
				var index = position++;
				foreach (var column in columns)
					values[column] = row.TryGetProperty(column, out var field) ? field : null;
				if (!Matches(values)) continue;
				var offset = result.TotalCount++;
				if (limit <= 0) continue;
				if (!sort)
				{
					if (offset >= skip && result.Rows.Count < size) result.Rows.Add(Copy(row));
					continue;
				}
				var rank = RankRow(index, values);
				if (heap.Count < limit) heap.Enqueue(index, rank);
				else heap.EnqueueDequeue(index, rank);
			}
		}
		if (!sort || result.TotalCount <= skip) return result;

		var discarded = keepTail ? result.TotalCount - heap.Count : 0;
		var selected = heap.UnorderedItems.OrderBy(item => item.Priority, Comparer<Rank>.Create(Compare))
			.Skip(skip - discarded).Take(size).Select(item => item.Element).ToArray();
		const int chunkSize = HrReportingEngine.StoredPageSize;
		var byPage = selected.ToLookup(index => index / chunkSize);
		var selectedPages = byPage.Select(group => group.Key).Order().ToArray();
		var output = new Dictionary<int, Dictionary<string, object?>>();
		await foreach (var (number, rows) in readPages(selectedPages))
			foreach (var index in byPage[number])
				output.Add(index, Copy(rows[index % chunkSize]));
		result.Rows = selected.Select(index => output[index]).ToList();
		return result;
	}

	private int Compare(Rank left, Rank right)
	{
		for (var i = 0; i < _query.Sorts.Count; i++)
		{
			var comparison = _query.Sorts[i].Direction == "asc"
				? ValueComparer.Instance.Compare(left.Keys[i], right.Keys[i])
				: ValueComparer.Instance.Compare(right.Keys[i], left.Keys[i]);
			if (comparison != 0) return comparison;
		}
		return left.Position.CompareTo(right.Position);
	}

	private static Dictionary<string, object?> Copy(JsonElement row) =>
		row.Deserialize<Dictionary<string, object?>>(HrReportingEngine.Json)!;
}
