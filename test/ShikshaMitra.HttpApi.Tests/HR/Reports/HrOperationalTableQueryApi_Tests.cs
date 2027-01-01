using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ClosedXML.Excel;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Employees.Settings;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Identity;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Reports;

public class HrOperationalTableApiTestFactory : ShikshaMitraApiTestFactory
{
	protected override bool InitializeTestData => false;
	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection([
			new("BackgroundWorkers:IsEnabled", "false")]));
	}
	protected override IHost CreateHost(IHostBuilder builder)
	{
		var host = base.CreateHost(builder);
		Task.Run(async () => {
			using var scope = host.Services.CreateScope();
			using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(null);
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var entity = await scope.ServiceProvider.GetRequiredService<ITenantManager>().CreateAsync("Synthetic operational tables");
			typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(entity, Guid.Parse(TestAuthHandler.TestTenantId));
			await scope.ServiceProvider.GetRequiredService<IRepository<Tenant, Guid>>().InsertAsync(entity);
			using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(entity.Id))
				await scope.ServiceProvider.GetRequiredService<IIdentityUserRepository>().InsertAsync(new IdentityUser(Guid.Parse(TestAuthHandler.TestUserId), "synthetic-table-reader", "table-reader@example.invalid", entity.Id));
			await unit.CompleteAsync();
		}).GetAwaiter().GetResult();
		return host;
	}
}

[Collection(ApiTestCollection.Name), TestModule(TestTraits.Modules.HR)]
public class HrOperationalTableQueryApi_Tests(HrOperationalTableApiTestFactory factory) : ShikshaMitraApiTestBase(factory), IClassFixture<HrOperationalTableApiTestFactory>
{
	private const string Root = "/api/hr/table-query";
	private static HrOperationalTableQueryRequest Request(string table = "employee-table", string column = "fullName") => new() {
		Table = table, Query = JsonSerializer.SerializeToElement(new { monthYear = "10-2026" }), Size = 5,
		Criteria = new() { Sorts = [new() { Column = column, Direction = "desc" }] }
	};
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Worker_Denies_Export_When_Grant_Is_Removed_After_Queueing()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var request = new HrTableExportRequest
		{
			Table = "employee-table",
			Query = JsonSerializer.SerializeToElement(new { }),
			Columns = [new() { Id = "fullName", Label = "Staff" }]
		};
		const string exports = "/api/hr/table-exports";
		using var response = await Client.PostAsJsonAsync(exports, request, JsonOptions);
		response.EnsureSuccessStatusCode();
		var job = (await response.Content.ReadFromJsonAsync<HrTableExportStatus>(JsonOptions))!;
		using var scope = Factory.Services.CreateScope();
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school);
		var runs = scope.ServiceProvider.GetRequiredService<IRepository<HrReportRun, Guid>>();
		var units = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		Guid attempt;
		using (var unit = units.Begin(requiresNew: true))
		{
			attempt = (await runs.GetAsync(job.Id)).AttemptId;
			await unit.CompleteAsync();
		}
		var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
		var before = accessor.HttpContext;
		try
		{
			accessor.HttpContext = new DefaultHttpContext();
			accessor.HttpContext.Request.Headers[AlwaysGrantPermissionChecker.TestPermissionsHeader] =
				ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View;
			await scope.ServiceProvider.GetRequiredService<HrTableExportJob>().ExecuteAsync(
				new() { RunId = job.Id, AttemptId = attempt, TenantId = school });
		}
		finally { accessor.HttpContext = before; }
		using var check = units.Begin(requiresNew: true);
		var result = await runs.GetAsync(job.Id);
		result.Status.ShouldBe("Failed");
		result.ExcelReady.ShouldBeFalse();
		result.PdfReady.ShouldBeFalse();
		await check.CompleteAsync();
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Typed_Filters_Count_And_Sort_Should_Precede_Response_Pagination_Across_Source_Pages()
	{
		var prefix = "TableQuery-" + Guid.NewGuid().ToString("N") + "-";
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true))
		{
			var repository = scope.ServiceProvider.GetRequiredService<IRepository<DocumentSetting, Guid>>();
			await repository.InsertManyAsync(Enumerable.Range(0, 125).Select(index => new DocumentSetting(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId),
				prefix + index.ToString("000"), index % 20 + 1, false, [DocumentType.Pdf])), true);
			await repository.InsertAsync(new DocumentSetting(Guid.NewGuid(), Guid.NewGuid(), prefix + "other-tenant", 20, false, [DocumentType.Pdf]), true);
			await unit.CompleteAsync();
		}
		var native = (await Client.GetFromJsonAsync<DocumentListResponse>("/api/employees/documents?page=2&pageSize=100", JsonOptions))!;
		native.TotalCount.ShouldBe(125);
		native.Items.Single(item => item.Title == prefix + "119").DocumentSize.ShouldBe(20);
		var input = Request("hr-document-settings", "documentSize");
		input.Criteria.Filters = [new() { Column = "title", Type = "startsWith", Value = JsonSerializer.SerializeToElement(prefix) },
			new() { Column = "documentSize", Type = "greaterThan", Value = JsonSerializer.SerializeToElement(18m) }];
		var response = await Client.PostAsJsonAsync(Root, input, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var first = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		first.GetProperty("totalCount").GetInt32().ShouldBe(12);
		first.GetProperty("items").GetArrayLength().ShouldBe(5);
		first.GetProperty("items")[0].GetProperty("title").GetString().ShouldBe(prefix + "019");
		input.Offset = 5;
		response = await Client.PostAsJsonAsync(Root, input, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var second = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		second.GetProperty("items")[0].GetProperty("title").GetString().ShouldBe(prefix + "119");
		second.GetProperty("totalCount").GetInt32().ShouldBe(12);

		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var workbook = await ExportAsync(new HrTableExportRequest {
			Table = input.Table, Query = JsonSerializer.SerializeToElement(new { criteria = input.Criteria }, HrReportingEngine.Json),
			Columns = [new() { Id = "title", Label = "Document" }, new() { Id = "documentSize", Label = "Size" }]
		}, 12);
		var sheet = workbook.Worksheet("Report");
		sheet.LastColumnUsed()!.ColumnNumber().ShouldBe(2);
		sheet.Cell(6, 1).GetString().ShouldBe(prefix + "019");
		sheet.Cell(11, 1).GetString().ShouldBe(prefix + "119");
		sheet.Rows(6, 17).Select(row => row.Cell(1).GetString()).Distinct().Count().ShouldBe(12);
		sheet.RowsUsed().SelectMany(row => row.CellsUsed()).ShouldNotContain(cell => cell.GetString().Contains("other-tenant", StringComparison.Ordinal));
	}

	private async Task<XLWorkbook> ExportAsync(HrTableExportRequest request, int count)
	{
		using var exportResponse = await Client.PostAsJsonAsync("/api/hr/table-exports", request, JsonOptions);
		exportResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await exportResponse.Content.ReadAsStringAsync());
		var export = (await exportResponse.Content.ReadFromJsonAsync<HrTableExportStatus>(JsonOptions))!;
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		{
			Guid attempt;
			using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
			{
				attempt = (await scope.ServiceProvider.GetRequiredService<IRepository<HrReportRun, Guid>>().GetAsync(export.Id)).AttemptId;
				await unit.CompleteAsync();
			}
			await scope.ServiceProvider.GetRequiredService<HrTableExportJob>().ExecuteAsync(new() { RunId = export.Id, AttemptId = attempt, TenantId = Guid.Parse(TestAuthHandler.TestTenantId) });
		}
		var state = (await Client.GetFromJsonAsync<HrTableExportStatus>($"/api/hr/table-exports/{export.Id}", JsonOptions))!;
		state.Status.ShouldBe("Completed", state.Error);
		state.RowCount.ShouldBe(count);
		using var response = await Client.GetAsync($"/api/hr/table-exports/{export.Id}/download");
		response.EnsureSuccessStatusCode();
		(response.Headers.CacheControl?.NoStore).ShouldBe(true);
		using var auditScope = Factory.Services.CreateScope();
		using var tenant = auditScope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var auditUnit = auditScope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var events = auditScope.ServiceProvider.GetRequiredService<IRepository<ShikshaMitra.HR.Audit.HrAuditEvent, Guid>>();
		var released = (await events.GetListAsync(x => x.EntityId == export.Id && x.Action == "report_file_released")).Single();
		released.ActorUserId.ShouldNotBeNull();
		JsonDocument.Parse(released.ContextJson!).RootElement.GetProperty("rowCount").GetInt32().ShouldBe(count);
		await auditUnit.CompleteAsync();
		return new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
	}
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Onboarding_matches_full_export_order_across_pages_and_school_local_minute_boundaries()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var prefix = "OB" + Guid.NewGuid().ToString("N")[..10];
		var start = new DateTime(2026, 12, 1, 18, 30, 0, DateTimeKind.Utc);
		EmployeeApplication Invite(Guid school, int index) => new(Guid.NewGuid(), school, $"{prefix}-{index}",
			Guid.NewGuid().ToString("N"), null, start.AddSeconds(index - 40), start.AddDays(-1),
			prefix, null, $"Person{index}", $"{prefix}{index}@example.test", null, "Teacher", null);
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var repository = scope.ServiceProvider.GetRequiredService<IRepository<EmployeeApplication, Guid>>();
			await repository.InsertManyAsync(Enumerable.Range(0, 147).Select(i => Invite(tenantId, i)), true);
			await repository.InsertAsync(Invite(Guid.NewGuid(), 76), true);
			await unit.CompleteAsync();
		}

		var input = Request("employee-onboarding-table", "tokenExpiresAt");
		input.Query = JsonSerializer.SerializeToElement(new { search = prefix, status = 0 });
		input.Offset = 47;
		input.Size = 12;
		input.Criteria.Filters = [
			new() { Column = "status", Type = "equals", Value = JsonSerializer.SerializeToElement("Invitation Sent") },
			new() { Column = "tokenExpiresAt", Type = "equals", Value = JsonSerializer.SerializeToElement("02-12-2026 00:00") }
		];
		var page = await PostAndReadAsync<JsonElement>(Root, input);
		page.GetProperty("totalCount").GetInt32().ShouldBe(60);
		var items = page.GetProperty("items").EnumerateArray().ToList();
		items.Select(x => x.GetProperty("applicationNumber").GetString())
			.ShouldBe(Enumerable.Range(41, 12).Reverse().Select(i => $"{prefix}-{i}"));
		items.All(x => x.GetProperty("status").GetInt32() == 0).ShouldBeTrue();

		// Force the display reader and check the same rows, including the projected DTO fields.
		input.Criteria.Filters.Add(new() { Column = "candidate", Type = "contains", Value = JsonSerializer.SerializeToElement(prefix) });
		var fallback = await PostAndReadAsync<JsonElement>(Root, input);
		fallback.GetProperty("items").GetRawText().ShouldBe(page.GetProperty("items").GetRawText());
		fallback.GetProperty("totalCount").GetInt32().ShouldBe(60);
		input.Criteria.Filters.RemoveAt(2);
		input.Offset = 60;
		var empty = await PostAndReadAsync<JsonElement>(Root, input);
		empty.GetProperty("totalCount").GetInt32().ShouldBe(60);
		empty.GetProperty("items").GetArrayLength().ShouldBe(0);

		using var workbook = await ExportAsync(new HrTableExportRequest {
			Table = input.Table,
			Query = JsonSerializer.SerializeToElement(new { search = prefix, status = 0, criteria = input.Criteria }, HrReportingEngine.Json),
			Columns = [new() { Id = "candidate", Label = "Candidate" }, new() { Id = "status", Label = "Status" }]
		}, 60);
		workbook.Worksheet("Report").Rows(6, 65).Select(row => row.Cell(1).GetString())
			.ShouldBe(Enumerable.Range(40, 60).Reverse().Select(i => $"{prefix} Person{i} {prefix}{i}@example.test"));
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Empty_And_Active_Criteria_Should_Honor_The_Same_Non_Page_Aligned_Offset()
	{
		Guid tenantId;
		var userId = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(null))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true))
		{
			var tenant = await scope.ServiceProvider.GetRequiredService<ITenantManager>().CreateAsync("Offset test " + Guid.NewGuid().ToString("N"));
			tenantId = tenant.Id;
			await scope.ServiceProvider.GetRequiredService<IRepository<Tenant, Guid>>().InsertAsync(tenant, true);
			using var tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
			await scope.ServiceProvider.GetRequiredService<IIdentityUserRepository>().InsertAsync(new IdentityUser(userId, "offset-reader", "offset@example.invalid", tenantId), true);
			var repository = scope.ServiceProvider.GetRequiredService<IRepository<DocumentSetting, Guid>>();
			await repository.InsertManyAsync(Enumerable.Range(0, 130).Select(index => new DocumentSetting(Guid.NewGuid(), tenantId,
				"OffsetQuery-" + index.ToString("000"), index + 1, false, [DocumentType.Pdf])), true);
			await unit.CompleteAsync();
		}
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenantId.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, userId.ToString());
		var native = (await client.GetFromJsonAsync<DocumentListResponse>("/api/employees/documents?page=1&pageSize=100", JsonOptions))!;
		native.TotalCount.ShouldBe(130);
		var expected = native.Items.Skip(1).Take(5).Select(item => item.Id).ToArray();
		expected.Length.ShouldBe(5);
		var input = new HrOperationalTableQueryRequest { Table = "hr-document-settings", Query = JsonSerializer.SerializeToElement(new { }), Offset = 1, Size = 5 };
		var response = await client.PostAsJsonAsync(Root, input, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var empty = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		empty.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ShouldBe(expected);
		empty.GetProperty("totalCount").GetInt32().ShouldBe(native.TotalCount);
		input.Criteria = new() { Filters = [new() { Column = "documentSize", Type = "greaterThan", Value = JsonSerializer.SerializeToElement(0) }] };
		response = await client.PostAsJsonAsync(Root, input, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var filtered = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		filtered.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ShouldBe(expected);
		filtered.GetProperty("totalCount").GetInt32().ShouldBe(native.TotalCount);
		input.Criteria = new(); input.Size = 500;
		response = await client.PostAsJsonAsync(Root, input, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		(await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("items").GetArrayLength().ShouldBe(Math.Min(500, native.TotalCount - 1));
	}
	[Theory, TestTier(TestTraits.Tiers.Critical)]
	[InlineData("employee-table", "fullName")]
	[InlineData("employee-icard-selection-table", "fullName")]
	[InlineData("employee-onboarding-table", "candidate")]
	[InlineData("employee-onboarding-table", "tokenExpiresAt")]
	[InlineData("hr-shifts", "shiftName")]
	[InlineData("hr-pf-rules", "name")]
	[InlineData("hr-professional-tax", "taxAmount")]
	[InlineData("hr-earning-components", "amount")]
	[InlineData("hr-deduction-components", "amount")]
	[InlineData("hr-icard-templates", "name")]
	[InlineData("esi-employee-impact", "employeeName")]
	public async Task Reporting_Permission_Should_Not_Replace_The_Owning_Screen_View(string table, string field)
	{
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, ShikshaMitraSubmodulePermissions.HR.Reports.Export);
		var response = await client.PostAsJsonAsync(Root, Request(table, field), JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
	}
	[Theory, TestTier(TestTraits.Tiers.Critical)]
	[InlineData("employee-table")]
	[InlineData("employee-icard-selection-table")]
	public async Task Claimed_Admin_Role_Should_Not_Replace_Current_Directory_Row_Scope(string table)
	{
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "admin");
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View);
		var response = await client.PostAsJsonAsync(Root, Request(table), JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var page = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		page.GetProperty("totalCount").GetInt32().ShouldBe(0);
		page.GetProperty("items").GetArrayLength().ShouldBe(0);
	}
	[Theory, TestTier(TestTraits.Tiers.Critical)]
	[InlineData("bankAccountNumber")]
	[InlineData("fullName; DROP TABLE AppEmployees")]
	[InlineData("actions")]
	public async Task Hidden_And_Unrecognized_Fields_Should_Be_Rejected(string column)
	{
		(await Client.PostAsJsonAsync(Root, Request(column: column), JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Anonymous_Requests_Should_Not_Run_An_Operational_Query()
	{
		using var anonymous = CreateAnonymousClient();
		(await anonymous.PostAsJsonAsync(Root, Request(), JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}
}
