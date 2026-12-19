using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Xunit;
using T = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport;

namespace ShikshaMitra.Transport;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Transport)]
public class TransportReportWorkspaceApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string Path = "/api/transport/report-workspace";

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Approved_catalog_and_all_report_readers_are_available_to_admin()
	{
		var catalog = await GetAndReadAsync<Result<TransportReportOptionsDto>>(
			$"{Path}/options?academicYearId={Factory.SeededAcademicYearId}&academicMediumId={Factory.SeededMediumId}");
		catalog.Data.ShouldNotBeNull();
		catalog.Data!.ReportTypes.Count.ShouldBe(23);
		catalog.Data.CanGenerate.ShouldBeTrue();
		var failures = new List<string>();
		foreach (var definition in catalog.Data.ReportTypes)
		{
			using var response = await Client.PostAsJsonAsync(Path + "/preview", Request(definition.Id), JsonOptions);
			if (response.StatusCode != HttpStatusCode.OK)
			{
				failures.Add($"{definition.Id}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
				continue;
			}
			var preview = await response.Content.ReadFromJsonAsync<Result<TransportReportPreviewDto>>(JsonOptions);
			if (preview?.Data is not { } data || data.Columns.Count == 0 || data.Rows.Count > 25 || data.TotalCount < data.Rows.Count)
				failures.Add($"{definition.Id}: invalid preview payload.");
		}
		failures.ShouldBeEmpty(string.Join(Environment.NewLine, failures));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task View_only_user_cannot_generate_or_view_finance_collection()
	{
		using var user = Factory.CreateClient();
		user.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			$"{T.Reports.View},{T.RouteManagement.View},{T.ApplicationManagement.View}");
		using var catalogResponse = await user.GetAsync($"{Path}/options?academicYearId={Factory.SeededAcademicYearId}&academicMediumId={Factory.SeededMediumId}");
		catalogResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await catalogResponse.Content.ReadAsStringAsync());
		var catalog = await catalogResponse.Content.ReadFromJsonAsync<Result<TransportReportOptionsDto>>(JsonOptions);
		catalog!.Data!.CanGenerate.ShouldBeFalse();
		catalog.Data.ReportTypes.Any(report => report.Id == "FeeCollection").ShouldBeFalse();
		using var finance = await user.PostAsJsonAsync(Path + "/preview", Request("FeeCollection"), JsonOptions);
		finance.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var create = await user.PostAsJsonAsync(Path + "/exports", Request("RouteRegister"), JsonOptions);
		create.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Queue_is_idempotent_and_history_is_scoped()
	{
		var request = Request("RouteRegister");
		request.Format = "excel";
		using var first = await Client.PostAsJsonAsync(Path + "/exports", request, JsonOptions);
		first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
		var created = (await first.Content.ReadFromJsonAsync<Result<TransportReportJobDto>>(JsonOptions))!.Data!;
		using var second = await Client.PostAsJsonAsync(Path + "/exports", request, JsonOptions);
		second.StatusCode.ShouldBe(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());
		(await second.Content.ReadFromJsonAsync<Result<TransportReportJobDto>>(JsonOptions))!.Data!.Id.ShouldBe(created.Id);
		using var history = await Client.GetAsync($"{Path}/exports?academicYearId={Factory.SeededAcademicYearId}&academicMediumId={Factory.SeededMediumId}&reportType=RouteRegister");
		history.StatusCode.ShouldBe(HttpStatusCode.OK, await history.Content.ReadAsStringAsync());
		(await history.Content.ReadAsStringAsync()).ShouldContain(created.Id.ToString());
		request.Format = "pdf";
		using var conflict = await Client.PostAsJsonAsync(Path + "/exports", request, JsonOptions);
		conflict.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Theory]
	[InlineData("pdf", "application/pdf", "%PDF")]
	[InlineData("excel", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "PK")]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Queued_reports_generate_downloadable_files(string format, string contentType, string signature)
	{
		var request = Request("RouteRegister");
		request.Format = format;
		var routeName = $"Report fixture {Guid.NewGuid():N}";
		using var routeResponse = await Client.PostAsJsonAsync($"/api/transport/routes?academicMediumId={Factory.SeededMediumId}",
			new CreateUpdateTransportRouteDto
			{
				RouteName = routeName, RouteCode = $"TR{Guid.NewGuid():N}"[..10].ToUpperInvariant(), RouteType = "pickup",
				Distance = 8.5m, StartPoint = "Campus", EndPoint = "City Center",
				PickupSchedule = new TransportScheduleDto { StartTime = DateTimeOffset.UtcNow.Date.AddHours(7), EndTime = DateTimeOffset.UtcNow.Date.AddHours(8) }
			}, JsonOptions);
		routeResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await routeResponse.Content.ReadAsStringAsync());
		request.RouteId = (await routeResponse.Content.ReadFromJsonAsync<Result<TransportRouteDto>>(JsonOptions))!.Data!.Id;
		using var preview = await Client.PostAsJsonAsync(Path + "/preview", request, JsonOptions);
		preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
		var result = (await preview.Content.ReadFromJsonAsync<Result<TransportReportPreviewDto>>(JsonOptions))!.Data!;
		result.TotalCount.ShouldBe(1);
		result.Rows.Single()["route"].ShouldBe(routeName);
		using var queued = await Client.PostAsJsonAsync(Path + "/exports", request, JsonOptions);
		queued.StatusCode.ShouldBe(HttpStatusCode.OK, await queued.Content.ReadAsStringAsync());
		var job = (await queued.Content.ReadFromJsonAsync<Result<TransportReportJobDto>>(JsonOptions))!.Data!;
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
			await scope.ServiceProvider.GetRequiredService<TransportReportRunner>().RunAsync(job.Id);
		using var download = await Client.GetAsync($"{Path}/exports/{job.Id}/download");
		download.StatusCode.ShouldBe(HttpStatusCode.OK, await download.Content.ReadAsStringAsync());
		download.Content.Headers.ContentType!.MediaType.ShouldBe(contentType);
		var content = await download.Content.ReadAsByteArrayAsync();
		Encoding.ASCII.GetString(content, 0, signature.Length).ShouldBe(signature);
		if (format == "excel")
		{
			using var archive = new ZipArchive(new MemoryStream(content));
			var textEntries = archive.Entries.Where(entry => entry.FullName.EndsWith(".xml", StringComparison.Ordinal)).ToArray();
			var contents = string.Join("\n", textEntries.Select(entry => { using var reader = new StreamReader(entry.Open()); return reader.ReadToEnd(); }));
			contents.ShouldContain(routeName);
		}
	}

	private TransportReportRequestDto Request(string type) => new()
	{
		ReportType = type, AcademicYearId = Factory.SeededAcademicYearId,
		AcademicMediumId = Factory.SeededMediumId, ClientKey = Guid.NewGuid().ToString()
	};
}
