using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.Common;

internal static class PublicHttpsConnection
{
	internal static bool IsPublicAddress(IPAddress address)
	{
		if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
		var bytes = address.GetAddressBytes();
		if (address.AddressFamily == AddressFamily.InterNetworkV6)
			return (bytes[0] & 0xe0) == 0x20 &&
				!(bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] < 2) &&
				!(bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8) &&
				!(bytes[0] == 0x20 && bytes[1] == 0x02) &&
				!(bytes[0] == 0x3f && bytes[1] == 0xff && bytes[2] < 0x10);
		if (address.AddressFamily != AddressFamily.InterNetwork) return false;
		return bytes[0] is not (0 or 10 or 127) && bytes[0] < 224 &&
			!(bytes[0] == 100 && bytes[1] is >= 64 and <= 127) && !(bytes[0] == 169 && bytes[1] == 254) &&
			!(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) && !(bytes[0] == 192 && bytes[1] == 168) &&
			!(bytes[0] == 192 && bytes[1] == 0) && !(bytes[0] == 192 && bytes[1] == 88 && bytes[2] == 99) &&
			!(bytes[0] == 198 && bytes[1] is 18 or 19) &&
			!(bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) && !(bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113);
	}

	internal static SocketsHttpHandler CreateHandler(Uri uri, IReadOnlyList<IPAddress> addresses)
	{
		var pinned = addresses.Distinct().ToArray();
		if (uri.Scheme != Uri.UriSchemeHttps || pinned.Length == 0 || pinned.Any(address => !IsPublicAddress(address)))
			throw new HttpRequestException("Invalid public HTTPS destination.");
		return new SocketsHttpHandler {
			AllowAutoRedirect = false,
			UseCookies = false,
			UseProxy = false,
			MaxResponseHeadersLength = 16,
			MaxResponseDrainSize = 0,
			ConnectCallback = (context, cancellationToken) => ConnectAsync(uri, pinned, context.DnsEndPoint, cancellationToken)
		};
	}

	private static async ValueTask<Stream> ConnectAsync(Uri uri, IReadOnlyList<IPAddress> addresses, DnsEndPoint requested,
		CancellationToken cancellationToken)
	{
		if (!string.Equals(uri.IdnHost, requested.Host, StringComparison.OrdinalIgnoreCase) || requested.Port != uri.Port)
			throw new HttpRequestException("Unexpected HTTPS destination.");
		foreach (var address in addresses)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
			try
			{
				await socket.ConnectAsync(new IPEndPoint(address, requested.Port), cancellationToken);
				return new NetworkStream(socket, ownsSocket: true);
			}
			catch (SocketException) { socket.Dispose(); }
			catch { socket.Dispose(); throw; }
		}
		throw new HttpRequestException("Could not connect to a validated HTTPS address.");
	}
}
