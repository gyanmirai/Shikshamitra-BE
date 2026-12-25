using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Reports;

// Do not hold a connection while a slow client drains the previous block.
internal sealed class HrWorkbookDownload(long length, Func<int, CancellationToken, Task<Stream>> open) : Stream
{
	private Stream? _block;
	private long _position;
	private bool _disposed;

	internal Task OpenFirstAsync(CancellationToken token = default) => OpenAsync(token);

	private async Task OpenAsync(CancellationToken token)
	{
		var block = await open(checked((int)(_position / HrWorkbookBuffer.BlockSize)), token);
		if (block.Length != Math.Min(HrWorkbookBuffer.BlockSize, length - _position))
		{
			await block.DisposeAsync();
			throw new InvalidDataException("Incomplete workbook block.");
		}
		_block = block;
	}

	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		cancellationToken.ThrowIfCancellationRequested();
		if (_position == length || buffer.IsEmpty) return 0;
		if (_block == null) await OpenAsync(cancellationToken);
		var count = await _block!.ReadAsync(buffer, cancellationToken);
		if (count == 0) throw new EndOfStreamException("Incomplete workbook.");
		_position += count;
		if (_position % HrWorkbookBuffer.BlockSize == 0 || _position == length)
		{
			await _block.DisposeAsync();
			_block = null;
		}
		return count;
	}

	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
		ReadAsync(buffer.AsMemory(offset, count), token).AsTask();

	protected override void Dispose(bool disposing)
	{
		if (disposing) _block?.Dispose();
		_disposed = true;
		base.Dispose(disposing);
	}

	public override long Length => length;
	public override long Position { get => _position; set => throw new NotSupportedException(); }
	public override bool CanRead => !_disposed;
	public override bool CanSeek => false;
	public override bool CanWrite => false;
	public override void Flush() { }
	public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
	public override void SetLength(long value) => throw new NotSupportedException();
}
