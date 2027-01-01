using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Common;
using ShikshaMitra.Students.Records;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AuditLogging;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Uow;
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
		download.Headers.CacheControl!.NoStore.ShouldBeTrue();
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

		using var viewer = Factory.CreateClient();
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{T.Reports.View},{T.RouteManagement.View}");
		using var denied = await viewer.GetAsync($"{Path}/exports/{job.Id}/download");
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var history = await viewer.GetFromJsonAsync<Result<PagedResultDto<TransportReportJobDto>>>(
			$"{Path}/exports?academicYearId={Factory.SeededAcademicYearId}&reportType=RouteRegister", JsonOptions);
		history!.Data!.Items.Single(row => row.Id == job.Id).CanDownload.ShouldBeFalse();

		using var missingSource = Factory.CreateClient();
		missingSource.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{T.Reports.View},{T.Reports.Add}");
		using var blocked = await missingSource.GetAsync($"{Path}/exports/{job.Id}/download");
		blocked.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var auditScope = Factory.Services.CreateScope();
		var services = auditScope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.Parse(TestAuthHandler.TestUserId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var logs = await db.Set<AuditLog>().AsNoTracking().Include(row => row.Actions)
			.Where(row => row.TenantId == tenantId && row.UserId == userId &&
				row.Actions.Any(action => action.ServiceName == "TransportReportExport")).ToListAsync();
		var events = logs.SelectMany(row => row.Actions).Where(action => action.Parameters!.Contains(job.Id.ToString(), StringComparison.Ordinal)).ToList();
		events.Select(action => action.MethodName).Order().ShouldBe(new[] { "Generated", "Released" });
		foreach (var action in events)
		{
			var metadata = JsonSerializer.Deserialize<JsonElement>(action.Parameters!);
			metadata.EnumerateObject().Select(item => item.Name).Order().ShouldBe(new[] { "format", "jobId", "purpose", "rowCount" });
			metadata.GetProperty("purpose").GetString().ShouldBe("Transport:RouteRegister");
			metadata.GetProperty("format").GetString().ShouldBe(format);
			metadata.GetProperty("rowCount").GetInt32().ShouldBe(1);
		}
		await unit.CompleteAsync();
		await VerifyRetentionAsync(job.Id, tenantId);
	}

	private async Task VerifyRetentionAsync(Guid id, Guid school)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var jobs = services.GetRequiredService<IRepository<StudentRecordReportJob, Guid>>();
		var blobs = services.GetRequiredService<IBlobContainer>();
		var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
		var retention = ActivatorUtilities.CreateInstance<StudentRecordReportRetentionService>(services, new ReportRetentionPolicy(config));
		var now = DateTimeOffset.UtcNow;
		string name;
		config["ReportRetention:HeldSchools"] = "none";
		config["ReportRetention:TransportCleanupSchools"] = school.ToString();
		await retention.PurgeAsync(now);
		using (var write = units.Begin(requiresNew: true, isTransactional: true))
		{
			var job = await jobs.GetAsync(id);
			name = job.BlobName.ShouldNotBeNull();
			typeof(StudentRecordReportJob).GetProperty(nameof(job.ExpiresAt))!.SetValue(job, now.AddMinutes(-1));
			await jobs.UpdateAsync(job);
			await write.CompleteAsync();
		}
		config["ReportRetention:HeldSchools"] = school.ToString();
		await retention.PurgeAsync(now);
		using (var expired = await Client.GetAsync($"{Path}/exports/{id}/download"))
			expired.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await blobs.ExistsAsync(name)).ShouldBeTrue();
		(await blobs.ExistsAsync(name + ".scope.json")).ShouldBeTrue();
		config["ReportRetention:HeldSchools"] = Guid.NewGuid().ToString();
		config["ReportRetention:TransportCleanupSchools"] = Guid.NewGuid().ToString();
		await retention.PurgeAsync(now);
		(await blobs.ExistsAsync(name)).ShouldBeTrue();
		config["ReportRetention:TransportCleanupSchools"] = school.ToString();
		await retention.PurgeAsync(now);
		await retention.PurgeAsync(now);
		(await blobs.ExistsAsync(name)).ShouldBeFalse();
		(await blobs.ExistsAsync(name + ".scope.json")).ShouldBeFalse();
		using var read = units.Begin(requiresNew: true);
		var stored = await jobs.GetAsync(id);
		stored.BlobName.ShouldBeNull();
		stored.RowCount.ShouldBe(1);
		await read.CompleteAsync();
	}

	[Fact]
	public void Retention_requires_valid_school_configuration_before_transport_cleanup()
	{
		var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
		var policy = new ReportRetentionPolicy(config);
		var school = Guid.NewGuid();
		policy.ForSchool(null).ShouldBe(ReportCleanupMode.Preserve);
		policy.ForSchool(Guid.Empty).ShouldBe(ReportCleanupMode.Preserve);
		policy.ForSchool(school).ShouldBe(ReportCleanupMode.ExistingReports);
		config["ReportRetention:TransportCleanupSchools"] = school.ToString();
		Should.Throw<InvalidOperationException>(() => policy.ForSchool(school));
		config["ReportRetention:HeldSchools"] = "invalid";
		Should.Throw<InvalidOperationException>(() => policy.ForSchool(school));
		config["ReportRetention:HeldSchools"] = school.ToString();
		policy.ForSchool(school).ShouldBe(ReportCleanupMode.Preserve);
		config["ReportRetention:HeldSchools"] = "none";
		policy.ForSchool(school).ShouldBe(ReportCleanupMode.IncludeTransport);
	}

	[Fact]
	public async Task Legacy_transport_reports_require_source_access_and_minimize_export_columns()
	{
		const string root = "/api/transport/reports";
		var query = $"?academicMediumId={Factory.SeededMediumId}&academicYearId={Factory.SeededAcademicYearId}";
		var formulaName = $"=Report{Guid.NewGuid():N}";
		using var route = await Client.PostAsJsonAsync($"/api/transport/routes?academicMediumId={Factory.SeededMediumId}",
			new CreateUpdateTransportRouteDto
			{
				RouteName = formulaName, RouteCode = $"TR{Guid.NewGuid():N}"[..10].ToUpperInvariant(), RouteType = "pickup",
				Distance = 5m, StartPoint = "Campus", EndPoint = "Town",
				PickupSchedule = new TransportScheduleDto { StartTime = DateTimeOffset.UtcNow.Date.AddHours(7), EndTime = DateTimeOffset.UtcNow.Date.AddHours(8) }
			}, JsonOptions);
		route.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var viewer = Factory.CreateClient();
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{T.Reports.View},{T.Reports.Add},{T.RouteManagement.View}");
		var catalog = await viewer.GetFromJsonAsync<Result<List<TransportReportCatalogItemDto>>>($"{root}/catalog{query}", JsonOptions);
		catalog!.Data!.ShouldContain(row => row.Key == "route-master");
		catalog.Data!.ShouldNotContain(row => row.Key == "driver-master" || row.Key == "transport-registered-students");
		using var routes = await viewer.GetAsync($"{root}/route-master/export{query}");
		routes.StatusCode.ShouldBe(HttpStatusCode.OK);
		routes.Headers.CacheControl!.NoStore.ShouldBeTrue();
		(await routes.Content.ReadAsStringAsync()).ShouldContain("'" + formulaName);
		foreach (var key in new[] { "driver-master", "transport-registered-students", "vehicle-insurance-expiry", "student-transport-cancellation" })
		{
			using var denied = await viewer.GetAsync($"{root}/{key}/export{query}");
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			using var preview = await viewer.GetAsync($"{root}/{key}{query}");
			preview.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			using var csv = await Client.GetAsync($"{root}/{key}/export{query}");
			csv.StatusCode.ShouldBe(HttpStatusCode.OK);
			var header = (await csv.Content.ReadAsStringAsync()).Split('\n')[0];
			foreach (var label in new[] { "License No", "Phone", "Reference No", "Remarks" }) header.ShouldNotContain(label);
		}
	}

	private TransportReportRequestDto Request(string type) => new()
	{
		ReportType = type, AcademicYearId = Factory.SeededAcademicYearId,
		AcademicMediumId = Factory.SeededMediumId, ClientKey = Guid.NewGuid().ToString()
	};
}
