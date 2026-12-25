using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Reports;

// ZIP writes synchronously. Drain full blocks between rows, before reading another
// page on the same unit of work. Only a single wide row can queue extra blocks.
internal sealed class HrWorkbookBuffer(Func<ReadOnlyMemory<byte>, Task> write) : Stream
{
	internal const int BlockSize = 256 * 1024;
	private readonly Queue<byte[]> _ready = new();
	private byte[] _buffer = new byte[BlockSize];
	private int _used;
	private long _length;

	internal bool HasBlock => _ready.Count != 0;

	public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

	public override void Write(ReadOnlySpan<byte> data)
	{
		_length += data.Length;
		while (!data.IsEmpty)
		{
			var size = Math.Min(data.Length, BlockSize - _used);
			data[..size].CopyTo(_buffer.AsSpan(_used));
			_used += size;
			data = data[size..];
			if (_used != BlockSize) continue;
			_ready.Enqueue(_buffer);
			_buffer = new byte[BlockSize];
			_used = 0;
		}
	}

	internal async Task DrainAsync()
	{
		while (_ready.TryDequeue(out var block)) await write(block);
	}

	internal async Task CompleteAsync()
	{
		await DrainAsync();
		if (_used > 0) await write(_buffer.AsMemory(0, _used));
	}

	public override long Length => _length;
	public override long Position { get => Length; set => throw new NotSupportedException(); }
	public override bool CanRead => false;
	public override bool CanSeek => false;
	public override bool CanWrite => true;
	public override void Flush() { }
	public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
	public override void SetLength(long value) => throw new NotSupportedException();
}
