using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace ShikshaMitra.Common.Middleware;

public sealed class ClamUploadScanner(IConfiguration configuration) : IDisposable
{
	private readonly SemaphoreSlim _capacity = new(4);

	public async Task<bool> IsCleanAsync(Stream file, CancellationToken cancellation)
	{
		await _capacity.WaitAsync(cancellation);
		try
		{
			using var client = new TcpClient(AddressFamily.InterNetwork);
			var port = configuration.GetValue("UploadScanning:Port", 3310);
			if (port is < 1 or > 65535)
				throw new InvalidDataException("Invalid UploadScanning:Port.");
			await client.ConnectAsync(IPAddress.Loopback, port, cancellation);
			await using var connection = client.GetStream();
			await connection.WriteAsync("zINSTREAM\0"u8.ToArray(), cancellation);
			var buffer = new byte[64 * 1024 + 4];
			int length;
			do
			{
				length = await file.ReadAsync(buffer.AsMemory(4), cancellation);
				BinaryPrimitives.WriteInt32BigEndian(buffer, length);
				await connection.WriteAsync(buffer.AsMemory(0, length + 4), cancellation);
			} while (length > 0);

			var reply = new byte[1024];
			var offset = 0;
			while (offset < reply.Length)
			{
				var count = await connection.ReadAsync(reply.AsMemory(offset), cancellation);
				if (count == 0) break;
				offset += count;
				if (reply[offset - 1] != 0) continue;
				if (reply.AsSpan(0, offset).SequenceEqual("stream: OK\0"u8)) return true;
				if (reply.AsSpan(0, offset).EndsWith(" FOUND\0"u8)) return false;
				break;
			}
			throw new InvalidDataException("Incomplete or unrecognized scanner response.");
		}
		finally
		{
			_capacity.Release();
		}
	}

	public void Dispose() => _capacity.Dispose();
}
