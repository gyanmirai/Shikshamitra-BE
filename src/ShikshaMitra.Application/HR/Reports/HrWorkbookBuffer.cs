using System;
using System.Collections.Generic;
using System.IO;

namespace ShikshaMitra.HR.Reports;

// ZipArchive can write sequentially. Keep one block while compressing, then
// allocate the exact byte array required by the database blob provider once.
internal sealed class HrWorkbookBuffer : Stream
{
	private readonly HrReportScratch _scratch = new();
	private readonly List<HrReportScratch.Block> _blocks = [];
	private readonly byte[] _buffer = new byte[256 * 1024];
	private int _used;

	public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

	public override void Write(ReadOnlySpan<byte> data)
	{
		while (!data.IsEmpty)
		{
			if (_used == _buffer.Length)
			{
				_blocks.Add(_scratch.Append(_buffer));
				_used = 0;
			}
			var size = Math.Min(data.Length, _buffer.Length - _used);
			data[..size].CopyTo(_buffer.AsSpan(_used));
			_used += size;
			data = data[size..];
		}
	}

	internal byte[] ToArray()
	{
		var result = new byte[checked((int)Length)];
		var offset = 0;
		foreach (var block in _blocks)
		{
			_scratch.Read(block).CopyTo(result, offset);
			offset += _buffer.Length;
		}
		_buffer.AsSpan(0, _used).CopyTo(result.AsSpan(offset));
		return result;
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) _scratch.Dispose();
		base.Dispose(disposing);
	}

	public override long Length => (long)_blocks.Count * _buffer.Length + _used;
	public override long Position { get => Length; set => throw new NotSupportedException(); }
	public override bool CanRead => false;
	public override bool CanSeek => false;
	public override bool CanWrite => true;
	public override void Flush() { }
	public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
	public override void SetLength(long value) => throw new NotSupportedException();
}
