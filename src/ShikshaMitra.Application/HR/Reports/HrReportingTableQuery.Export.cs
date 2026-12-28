using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Reports;

public sealed partial class HrReportingTableQuery
{
	internal async IAsyncEnumerable<Dictionary<string, object?>> ProjectExportAsync(
		IAsyncEnumerable<(int Number, JsonElement Rows)> pages,
		Func<JsonElement, Dictionary<string, object?>> project, Func<Task> ensureActive, int? pdfColumns = null)
	{
		var query = QueryColumns();
		var values = new Dictionary<string, object?>(query.Length);
		using var sorted = new ExportSort(this);
		var count = 0;
		await foreach (var (number, rows) in pages)
		{
			// Check once per fetched block, including scans whose filters match no rows.
			if (number % HrReportingPages.BatchSize == 0) await ensureActive();
			foreach (var row in rows.EnumerateArray())
			{
				foreach (var column in query)
					values[column] = row.TryGetProperty(column, out var field) ? field : null;
				if (!Matches(values)) continue;
				count++;
				if (pdfColumns.HasValue) HrReportingDocumentWriter.EnsurePdfSize(count, pdfColumns.Value);
				if (_query.Sorts.Count == 0) yield return project(row);
				else sorted.Add(RankRow(count, values), row);
			}
		}
		if (_query.Sorts.Count == 0 || count == 0) yield break;
		await ensureActive();
		await sorted.PrepareMergeAsync(ensureActive);
		foreach (var row in sorted.ReadSorted()) yield return project(row);
	}

	private sealed class ExportSort(HrReportingTableQuery query) : IDisposable
	{
		private readonly HrReportScratch _scratch = new();
		private const int MaxReaders = 16;
		private List<List<HrReportScratch.Block>> _runs = [];
		private readonly List<(Rank Key, JsonElement Row)> _buffer = [];
		private int _bytes;

		public void Add(Rank key, JsonElement row)
		{
			// Each source page is disposed as the scan advances.
			if (_buffer.Count == 4096 || _bytes >= 4 * 1024 * 1024) Spill();
			_buffer.Add((key, row.Clone()));
			_bytes += JsonMarshal.GetRawUtf8Value(row).Length;
		}

		private void Spill()
		{
			_buffer.Sort((a, b) => query.Compare(a.Key, b.Key));
			_runs.Add(Write(_buffer.Select(x => x.Row)));
			_buffer.Clear();
			_bytes = 0;
		}

		private List<HrReportScratch.Block> Write(IEnumerable<JsonElement> rows)
		{
			var run = new List<HrReportScratch.Block>();
			var data = new ArrayBufferWriter<byte>();
			using var writer = new Utf8JsonWriter(data);
			foreach (var row in rows)
			{
				if (writer.CurrentDepth == 0) writer.WriteStartArray();
				// Borrowed elements are valid only until the merge advances its reader.
				writer.WriteRawValue(JsonMarshal.GetRawUtf8Value(row), skipInputValidation: true);
				if (writer.BytesPending + writer.BytesCommitted >= 32 * 1024) Flush();
			}
			if (writer.CurrentDepth != 0) Flush();
			return run;

			void Flush()
			{
				writer.WriteEndArray();
				writer.Flush();
				run.Add(_scratch.Append(data.WrittenSpan.ToArray()));
				data.ResetWrittenCount();
				writer.Reset(data);
			}
		}

		public async Task PrepareMergeAsync(Func<Task> ensureActive)
		{
			if (_runs.Count == 0)
			{
				_buffer.Sort((a, b) => query.Compare(a.Key, b.Key));
				return;
			}
			Spill();
			while (_runs.Count > MaxReaders)
			{
				var next = new List<List<HrReportScratch.Block>>();
				foreach (var group in _runs.Chunk(MaxReaders))
				{
					await ensureActive();
					next.Add(group.Length == 1 ? group[0] : Write(Merge(group)));
				}
				_runs = next;
			}
		}

		public IEnumerable<JsonElement> ReadSorted() =>
			_runs.Count == 0 ? _buffer.Select(x => x.Row) : Merge(_runs);

		private IEnumerable<JsonElement> Merge(IEnumerable<List<HrReportScratch.Block>> runs)
		{
			// The runs are consecutive capture ranges. Their index breaks ties across runs.
			var queue = new PriorityQueue<int, Rank>(Comparer<Rank>.Create(query.Compare));
			var values = new Dictionary<string, object?>(query._query.Sorts.Count);
			var cursors = runs.Select(run => Read(run).GetEnumerator()).ToArray();
			try
			{
				for (var i = 0; i < cursors.Length; i++) Advance(i);
				while (queue.TryDequeue(out var index, out _))
				{
					yield return cursors[index].Current;
					Advance(index);
				}
			}
			finally
			{
				foreach (var cursor in cursors) cursor.Dispose();
			}

			void Advance(int index)
			{
				var cursor = cursors[index];
				if (!cursor.MoveNext()) return;
				foreach (var sort in query._query.Sorts)
					values[sort.Column] = cursor.Current.TryGetProperty(sort.Column, out var value) ? value : null;
				queue.Enqueue(index, query.RankRow(index, values));
			}
		}

		private IEnumerable<JsonElement> Read(List<HrReportScratch.Block> run)
		{
			foreach (var block in run)
			{
				using var document = JsonDocument.Parse(_scratch.Read(block));
				foreach (var row in document.RootElement.EnumerateArray()) yield return row;
			}
		}

		public void Dispose() => _scratch.Dispose();
	}
}
