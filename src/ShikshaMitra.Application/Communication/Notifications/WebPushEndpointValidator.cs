using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Common;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Communication.Notifications;

public interface IWebPushEndpointDnsResolver
{
	Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken);
}
public sealed record ValidatedWebPushEndpoint(Uri Uri, IReadOnlyList<IPAddress> Addresses);

public sealed class WebPushEndpointValidator(IConfiguration configuration, IWebPushEndpointDnsResolver dns) : ITransientDependency
{
	private const string Invalid = NotificationErrorCodes.PushEndpointInvalid;
	public async Task<ValidatedWebPushEndpoint> ValidateAsync(string endpoint, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > 2048 || endpoint.Any(char.IsControl) || endpoint.Contains('\\') ||
			!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
			uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.HostNameType != UriHostNameType.Dns || uri.Host.EndsWith('.') ||
			!ReadAllowedOrigins(configuration).Any(allowed =>
				string.Equals(allowed.IdnHost, uri.IdnHost, StringComparison.OrdinalIgnoreCase) && allowed.Port == uri.Port))
			throw new BusinessException(Invalid);
		IPAddress[] addresses;
		try { addresses = await dns.ResolveAsync(uri.IdnHost, cancellationToken).WaitAsync(TimeSpan.FromSeconds(3), cancellationToken); }
		catch (Exception error) when (error is SocketException or TimeoutException or ArgumentException)
		{
			throw new BusinessException(Invalid);
		}
		if (addresses.Length == 0 || addresses.Any(x => !PublicHttpsConnection.IsPublicAddress(x))) throw new BusinessException(Invalid);
		return new(uri, addresses.Distinct().ToArray());
	}

	internal static IEnumerable<Uri> ReadAllowedOrigins(IConfiguration configuration)
	{
		foreach (var entry in configuration.GetSection("Notifications:WebPush:AllowedOrigins").GetChildren())
		{
			var value = entry.Value;
			if (string.IsNullOrWhiteSpace(value) || value.Length > 2048 || value.Any(char.IsControl) || value.Contains('\\'))
				continue;

			if (Uri.TryCreate(value, UriKind.Absolute, out var origin) && origin.Scheme == Uri.UriSchemeHttps &&
				origin.HostNameType == UriHostNameType.Dns && !origin.IsLoopback && !origin.Host.EndsWith('.') && origin.Port > 0 &&
				origin.UserInfo.Length == 0 && origin.AbsolutePath == "/" && origin.Query.Length == 0 && origin.Fragment.Length == 0)
				yield return origin;
		}
	}

}

[ExposeServices(typeof(IWebPushEndpointDnsResolver))]
public sealed class WebPushEndpointDnsResolver : IWebPushEndpointDnsResolver, ITransientDependency
{
	public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) => Dns.GetHostAddressesAsync(host, cancellationToken);
}
