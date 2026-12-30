using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Infrastructure.Traits;
using Xunit;

namespace ShikshaMitra.Security;

public sealed class CorsTestFactory : ShikshaMitraApiTestFactory
{
	protected override bool InitializeTestData => false;

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
		{
			["App:CorsOrigins"] = "https://app.example.test/,https://*.schools.example.test"
		}));
	}
}

[TestModule(TestTraits.Modules.Security)]
[TestTier(TestTraits.Tiers.Critical)]
public class CorsApi_Tests(CorsTestFactory factory) : IClassFixture<CorsTestFactory>
{
	private const string Session = "/api/host/session-context?includePermissions=true";
	private const string App = "https://app.example.test";

	[Theory]
	[InlineData(App, "GET", "authorization")]
	[InlineData("https://one.schools.example.test", "PUT", "authorization,content-type,__tenant")]
	public async Task Allowed_preflight_caches_only_the_requested_method_and_headers_for_one_minute(
		string origin, string method, string headers)
	{
		using var client = factory.CreateClient();
		using var request = Preflight(origin, method, headers);
		using var response = await client.SendAsync(request);

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		Assert.Equal(origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
		Assert.Equal("true", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Credentials")));
		Assert.Equal(method, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Methods")));
		Assert.Equal(headers, string.Join(",", response.Headers.GetValues("Access-Control-Allow-Headers")));
		Assert.Equal("60", Assert.Single(response.Headers.GetValues("Access-Control-Max-Age")));
	}

	[Theory]
	[InlineData("http://app.example.test")]
	[InlineData("https://one.schools.example.test.invalid")]
	[InlineData("null")]
	public async Task Denied_preflight_returns_no_origin_credentials_or_cache_permission(string origin)
	{
		using var client = factory.CreateClient();
		using var request = Preflight(origin, "GET", "authorization");
		using var response = await client.SendAsync(request);

		Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
		Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
		Assert.False(response.Headers.Contains("Access-Control-Max-Age"));
	}

	[Fact]
	public async Task Allowed_origin_still_needs_authentication_on_the_actual_request()
	{
		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add("Origin", App);
		client.DefaultRequestHeaders.Add("X-Skip-Auth", "true");
		using var response = await client.GetAsync(Session);

		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
		Assert.Equal(App, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
		Assert.False(response.Headers.Contains("Access-Control-Max-Age"));
	}

	private static HttpRequestMessage Preflight(string origin, string method, string headers)
	{
		var request = new HttpRequestMessage(HttpMethod.Options, Session);
		request.Headers.Add("Origin", origin);
		request.Headers.Add("Access-Control-Request-Method", method);
		request.Headers.Add("Access-Control-Request-Headers", headers);
		return request;
	}
}