using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Communication.Notifications;

public interface IWebPushEndpointClientFactory
{
	HttpClient Create(ValidatedWebPushEndpoint endpoint);
}

[ExposeServices(typeof(IWebPushEndpointClientFactory))]
public sealed class WebPushEndpointClientFactory : IWebPushEndpointClientFactory, ITransientDependency
{
	public HttpClient Create(ValidatedWebPushEndpoint endpoint) => new(new DiscardProviderContent(CreateHandler(endpoint)));

	internal static SocketsHttpHandler CreateHandler(ValidatedWebPushEndpoint endpoint) =>
		PublicHttpsConnection.CreateHandler(endpoint.Uri, endpoint.Addresses);

	private sealed class DiscardProviderContent(HttpMessageHandler transport) : DelegatingHandler(transport)
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var response = await base.SendAsync(request, cancellationToken);
			response.Content.Dispose();
			response.Content = new ByteArrayContent([]);
			response.ReasonPhrase = null;
			return response;
		}
	}
}
