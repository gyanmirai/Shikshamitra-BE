using System;
using System.Collections.Generic;
using System.Text.Json;

namespace ShikshaMitra.HR.Reports;

// Exceptional text must be written in the shared string part after the sheets.
// Keep insertion order without retaining every cell in memory.
internal sealed class HrWorkbookStrings : IDisposable
{
	private readonly HrReportScratch _scratch = new();
	private readonly List<HrReportScratch.Block> _blocks = [];
	private readonly List<string> _pending = [];
	private int _characters;
	internal int Count { get; private set; }

	internal void Add(string text)
	{
		_pending.Add(text);
		Count++;
		_characters += text.Length;
		if (_characters < 64 * 1024) return;
		_blocks.Add(_scratch.Append(JsonSerializer.SerializeToUtf8Bytes(_pending)));
		_pending.Clear();
		_characters = 0;
	}

	internal IEnumerable<string> Read()
	{
		foreach (var block in _blocks)
			foreach (var text in JsonSerializer.Deserialize<string[]>(_scratch.Read(block))!)
				yield return text;
		foreach (var text in _pending) yield return text;
	}

	public void Dispose() => _scratch.Dispose();
}
