using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Common.Middleware;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.SchoolDocuments;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Xunit;

namespace ShikshaMitra.TenantSettings;

public sealed class SchoolDocumentScan_Tests(ScanTestFactory factory) : IClassFixture<ScanTestFactory>
{
	[Theory]
	[InlineData("Staging", null, false, true)]
	[InlineData("Staging", "false", false, true)]
	[InlineData("Staging", "true", false, false)]
	[InlineData("Production", "true", false, true)]
	[InlineData("Test", "true", false, true)]
	[InlineData("Development", "true", true, true)]
	[InlineData("Development", null, false, false)]
	public void Only_staging_can_pause_required_scans(string environment, string? pause, bool enableDev, bool expected)
	{
		var settings = new ConfigurationBuilder().AddInMemoryCollection([
			new("UploadScanning:PauseInStaging", pause),
			new("UploadScanning:EnableInDevelopment", enableDev.ToString())
		]).Build();
		UploadScanFilter.IsRequired(environment, settings).ShouldBe(expected);
	}

	private const string Route = "/api/institute-setup/school-documents";

	[Theory]
	[InlineData("stream: OK\0", 200)]
	[InlineData("stream: synthetic-match FOUND\0", 422)]
	[InlineData("stream: unreadable ERROR\0", 503)]
	[InlineData("stream: OK", 503)]
	public async Task Every_file_needs_a_complete_clean_verdict_before_save(string verdict, int expected)
	{
		var tenant = Guid.NewGuid();
		await factory.SeedTenantAsync(tenant);
		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant.ToString());
		using var form = new MultipartFormDataContent();
		form.Add(new StringContent("Synthetic upload"), "name");
		form.Add(new StringContent("0"), "category");
		var first = SchoolIdentityTestImage.Png(32, 64);
		var second = SchoolIdentityTestImage.Png(64, 32);
		form.Add(new ByteArrayContent(first) { Headers = { ContentType = new("image/png") } }, "files", "one.png");
		form.Add(new ByteArrayContent(second) { Headers = { ContentType = new("image/png") } }, "files", "two.png");

		using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var scanning = SimulateScannerAsync(first, second, verdict, deadline.Token);
		using var response = await client.PostAsync(Route, form, deadline.Token);
		((int)response.StatusCode).ShouldBe(expected);
		await scanning;
		response.Headers.CacheControl!.NoStore.ShouldBeTrue();
		if (expected != 200)
		{
			(await response.Content.ReadAsStringAsync()).ShouldNotContain("synthetic-match");
			(await client.GetFromJsonAsync<PagedResultDto<SchoolDocumentDto>>(Route))!.TotalCount.ShouldBe(0);
			return;
		}

		var document = (await response.Content.ReadFromJsonAsync<SchoolDocumentDto>())!;
		var id = document.Files.Single(file => file.FileName == "two.png").Id;
		(await client.GetByteArrayAsync($"{Route}/{document.Id}/files/{id}")).ShouldBe(second);
	}

	private async Task SimulateScannerAsync(byte[] first, byte[] second, string verdict, CancellationToken ct)
	{
		foreach (var (expected, reply) in new[] { (first, "stream: OK\0"), (second, verdict) })
		{
			using var client = await factory.Listener.AcceptTcpClientAsync(ct);
			await using var stream = client.GetStream();
			var command = new byte[10];
			await stream.ReadExactlyAsync(command, ct);
			Encoding.ASCII.GetString(command).ShouldBe("zINSTREAM\0");
			using var received = new MemoryStream();
			var header = new byte[4];
			while (true)
			{
				await stream.ReadExactlyAsync(header, ct);
				var count = BinaryPrimitives.ReadInt32BigEndian(header);
				if (count == 0) break;
				count.ShouldBeInRange(1, 65536);
				var bytes = new byte[count];
				await stream.ReadExactlyAsync(bytes, ct);
				received.Write(bytes);
			}
			received.ToArray().ShouldBe(expected);
			await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), ct);
		}
	}
}

public sealed class ScanTestFactory : SchoolDocumentsTestFactory
{
	public TcpListener Listener { get; } = new(IPAddress.Loopback, 0);

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		Listener.Start();
		builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection([
			new("UploadScanning:EnableInDevelopment", "true"),
			new("UploadScanning:Port", ((IPEndPoint)Listener.LocalEndpoint).Port.ToString())
		]));
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing) Listener.Stop();
		base.Dispose(disposing);
	}
}
