using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Shouldly;
using ShikshaMitra.Common;
using Xunit;

namespace ShikshaMitra.Application.Tests.Common;

public class PdfRemoteAssetReader_Tests
{
	private const string Approved = "https://assets.example.test/school/logo.png";
	private static IConfiguration Configuration(params string[] urls)
	{
		var values = new Dictionary<string, string?>();
		for (var i = 0; i < urls.Length; i++) values.Add($"Pdf:AllowedRemoteAssets:{i}", urls[i]);
		return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
	}

	[Fact]
	public async Task Downloads_are_disabled_without_an_explicit_asset_approval()
	{
		var assets = new PdfRemoteAssetReader(Configuration());
		await Should.ThrowAsync<HttpRequestException>(() => new ImageService(assets).LoadImageAsync(Approved, default));
		await Should.ThrowAsync<HttpRequestException>(() => new FontService(assets).LoadFontAsync(Approved, default));
	}

	[Fact]
	public void Only_the_configured_asset_can_be_selected()
	{
		PdfRemoteAssetReader.ResolveAllowedUri(Approved, Configuration(Approved)).AbsoluteUri.ShouldBe(Approved);
	}

	[Theory]
	[InlineData("http://assets.example.test/school/logo.png")]
	[InlineData("https://assets.example.test:444/school/logo.png")]
	[InlineData("https://assets.example.test./school/logo.png")]
	[InlineData("https://assets.example.test/school/other.png")]
	[InlineData("https://assets.example.test/school/logo.png?token=test")]
	[InlineData("https://assets.example.test/school/logo.png#fragment")]
	[InlineData("https://user:secret@assets.example.test/school/logo.png")]
	[InlineData("https://127.0.0.1/school/logo.png")]
	[InlineData("https://[::1]/school/logo.png")]
	[InlineData("https://assets.example.test\\school/logo.png")]
	[InlineData("file:///school/logo.png")]
	public void Unapproved_or_unsafe_urls_are_denied(string source)
	{
		Should.Throw<HttpRequestException>(() => PdfRemoteAssetReader.ResolveAllowedUri(source, Configuration(Approved)));
	}

	[Theory]
	[InlineData("http://assets.example.test/school/logo.png")]
	[InlineData("https://assets.example.test/school/logo.png?token=test")]
	[InlineData("https://127.0.0.1/school/logo.png")]
	public void Unsafe_configuration_does_not_enable_a_destination(string source)
	{
		Should.Throw<HttpRequestException>(() => PdfRemoteAssetReader.ResolveAllowedUri(source, Configuration(source)));
	}

	[Theory]
	[InlineData("127.0.0.1")]
	[InlineData("169.254.169.254")]
	[InlineData("192.168.1.1")]
	[InlineData("::ffff:10.0.0.1")]
	[InlineData("2002:a00:1::")]
	[InlineData("2001::1")]
	[InlineData("3fff::1")]
	public void Any_non_public_dns_result_blocks_the_connection(string address)
	{
		Should.Throw<HttpRequestException>(() => PublicHttpsConnection.CreateHandler(new Uri(Approved),
			[IPAddress.Parse("8.8.8.8"), IPAddress.Parse(address)]));
	}

	[Fact]
	public async Task Pinned_handler_rejects_other_hosts_and_has_no_redirects_cookies_or_proxy()
	{
		using var handler = PublicHttpsConnection.CreateHandler(new Uri(Approved), [IPAddress.Parse("8.8.8.8")]);
		handler.AllowAutoRedirect.ShouldBeFalse();
		handler.UseCookies.ShouldBeFalse();
		handler.UseProxy.ShouldBeFalse();
		using var client = new HttpClient(handler, disposeHandler: false);
		await Should.ThrowAsync<HttpRequestException>(() => client.GetAsync("https://other.example.test/logo.png"));
	}

	[Fact]
	public async Task Complete_small_asset_is_returned()
	{
		using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
		(await PdfRemoteAssetReader.ReadResponseAsync(response, default)).ShouldBe(new byte[] { 1, 2, 3 });
	}

	[Fact]
	public async Task Redirection_and_empty_assets_are_rejected()
	{
		using var redirect = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
		await Should.ThrowAsync<HttpRequestException>(() => PdfRemoteAssetReader.ReadResponseAsync(redirect, default));
		using var empty = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
		await Should.ThrowAsync<HttpRequestException>(() => PdfRemoteAssetReader.ReadResponseAsync(empty, default));
	}

	[Fact]
	public async Task Oversized_asset_is_rejected_from_header_or_stream()
	{
		using var declared = new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new ByteArrayContent(new byte[PdfRemoteAssetReader.MaxAssetBytes + 1])
		};
		await Should.ThrowAsync<HttpRequestException>(() => PdfRemoteAssetReader.ReadResponseAsync(declared, default));
		using var streamed = new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new StreamContent(new NonSeekableStream(new byte[PdfRemoteAssetReader.MaxAssetBytes + 1]))
		};
		streamed.Content.Headers.ContentLength.ShouldBeNull();
		await Should.ThrowAsync<HttpRequestException>(() => PdfRemoteAssetReader.ReadResponseAsync(streamed, default));
	}

	[Fact]
	public async Task Cancellation_stops_asset_reading()
	{
		using var cancellation = new CancellationTokenSource();
		cancellation.Cancel();
		using var response = new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new StreamContent(new NonSeekableStream([1, 2, 3]))
		};
		await Should.ThrowAsync<OperationCanceledException>(() => PdfRemoteAssetReader.ReadResponseAsync(response, cancellation.Token));
	}

	private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
	{
		public override bool CanSeek => false;
	}
}
