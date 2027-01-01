using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Common;

public sealed class PdfRemoteAssetReader(IConfiguration configuration) : ITransientDependency
{
	internal const int MaxAssetBytes = 5 * 1024 * 1024;

	internal async Task<byte[]> ReadAsync(string source, CancellationToken cancellationToken)
	{
		var uri = ResolveAllowedUri(source, configuration);
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		var addresses = await Dns.GetHostAddressesAsync(uri.IdnHost, timeout.Token);
		using var handler = PublicHttpsConnection.CreateHandler(uri, addresses);
		using var client = new HttpClient(handler, disposeHandler: false);
		using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
		return await ReadResponseAsync(response, timeout.Token);
	}

	internal static Uri ResolveAllowedUri(string source, IConfiguration configuration)
	{
		if (!TryReadUri(source, out var candidate) ||
			!configuration.GetSection("Pdf:AllowedRemoteAssets").GetChildren().Any(entry =>
				TryReadUri(entry.Value, out var allowed) && allowed.AbsoluteUri == candidate.AbsoluteUri))
			throw new HttpRequestException("The PDF remote asset is not approved.");
		return candidate;
	}

	private static bool TryReadUri(string? value, out Uri uri)
	{
		if (!string.IsNullOrWhiteSpace(value) && value.Length <= 2048 &&
			!value.Any(char.IsWhiteSpace) && !value.Any(char.IsControl) && !value.Contains('\\') &&
			Uri.TryCreate(value, UriKind.Absolute, out var candidate) &&
			candidate.Scheme == Uri.UriSchemeHttps && candidate.Port == 443 &&
			candidate.HostNameType == UriHostNameType.Dns && !candidate.IsLoopback && !candidate.Host.EndsWith('.') &&
			candidate.UserInfo.Length == 0 && candidate.Query.Length == 0 && candidate.Fragment.Length == 0)
		{
			uri = candidate;
			return true;
		}
		uri = null!;
		return false;
	}

	internal static async Task<byte[]> ReadResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
	{
		response.EnsureSuccessStatusCode();
		if (response.Content.Headers.ContentLength > MaxAssetBytes)
			throw new HttpRequestException("The PDF remote asset is too large.");
		await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
		using var output = new MemoryStream();
		var buffer = new byte[64 * 1024];
		int count;
		while ((count = await source.ReadAsync(buffer, cancellationToken)) > 0)
		{
			if (output.Length + count > MaxAssetBytes)
				throw new HttpRequestException("The PDF remote asset is too large.");
			output.Write(buffer, 0, count);
		}
		if (output.Length == 0) throw new HttpRequestException("The PDF remote asset is empty.");
		return output.ToArray();
	}
}
