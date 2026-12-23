using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Employees;

internal static class ProfileRevisionTestClient
{
	internal static Task<HttpResponseMessage> PutCurrentProfileAsync<T>(
		this HttpClient client, string url, T value, JsonSerializerOptions options) =>
		client.PutCurrentProfileAsync(url, JsonContent.Create(value, options: options));

	internal static async Task<HttpResponseMessage> PutCurrentProfileAsync(
		this HttpClient client, string url, HttpContent body)
	{
		using var snapshot = await client.GetAsync(url);
		using var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = body };
		if (snapshot.Headers.ETag is { } revision) request.Headers.IfMatch.Add(revision);
		return await client.SendAsync(request);
	}
}
