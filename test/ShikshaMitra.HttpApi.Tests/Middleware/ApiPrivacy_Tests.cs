using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using ShikshaMitra.Common.Middleware;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Middleware;

public class ApiPrivacy_Tests
{
	private const string Asset = "/api/institute-setup/school-identity/branding/logo";

	[Theory]
	[InlineData("/api/files/document.pdf", 200)]
	[InlineData("/API/files/video", 206)]
	[InlineData("/api/student/profile", 200)]
	[InlineData("/api/student/profile", 401)]
	[InlineData("/api/student/profile", 403)]
	[InlineData("/api/student/profile", 500)]
	[InlineData(Asset, 403)]
	public async Task Private_responses_override_late_cache_headers(string path, int status)
	{
		using var server = await CreateServerAsync(status, "public, max-age=3600");
		using var client = server.GetTestClient();
		using var response = await client.GetAsync(path);
		((int)response.StatusCode).ShouldBe(status);
		response.Headers.CacheControl!.Private.ShouldBeTrue();
		response.Headers.CacheControl.NoStore.ShouldBeTrue();
		response.Headers.CacheControl.Public.ShouldBeFalse();
		response.Headers.GetValues("X-Content-Type-Options").ShouldContain("nosniff");
		(await response.Content.ReadAsStringAsync()).ShouldBe("fixture");
	}

	[Theory]
	[InlineData(Asset, 200, false)]
	[InlineData(Asset, 304, false)]
	[InlineData("/api/institute-setup/school-identity/branding/banner", 200, false)]
	[InlineData(Asset, 403, true)]
	[InlineData("/api/files/private", 200, true)]
	public async Task Only_identity_assets_can_revalidate(string path, int status, bool noStore)
	{
		using var server = await CreateServerAsync(status, "private, no-cache");
		using var client = server.GetTestClient();
		using var response = await client.GetAsync(path);
		response.Headers.CacheControl!.NoStore.ShouldBe(noStore);
		response.Headers.CacheControl.NoCache.ShouldBeTrue();
		response.Headers.ETag!.Tag.ShouldBe("\"v1\"");
	}

	[Fact]
	public async Task Non_api_content_keeps_its_policy()
	{
		using var server = await CreateServerAsync(200, "public, max-age=3600");
		using var client = server.GetTestClient();
		using var response = await client.GetAsync("/api-docs/app.js");
		response.Headers.CacheControl!.Public.ShouldBeTrue();
	}

	private static Task<IHost> CreateServerAsync(int status, string cache) =>
		new HostBuilder().ConfigureWebHost(web => web.UseTestServer().Configure(app =>
		{
			app.UseMiddleware<ApiPrivacyMiddleware>();
			app.Run(context =>
			{
				context.Response.StatusCode = status;
				context.Response.OnStarting(() =>
				{
					context.Response.Headers.CacheControl = cache;
					context.Response.Headers.ETag = "\"v1\"";
					return Task.CompletedTask;
				});
				return status == 304 ? Task.CompletedTask : context.Response.WriteAsync("fixture");
			});
		})).StartAsync();
}
