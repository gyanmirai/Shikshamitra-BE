using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students.Records;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HttpApi.Tests.Students.Records;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Students)]
[TestTier(TestTraits.Tiers.Important)]
public sealed class StudentRecordReportHistoryApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string Route = "/api/students/records/reports";
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);

	[Fact]
	public async Task History_filters_owned_records_by_title_and_type_before_counting_and_paging()
	{
		var requester = await CreateRequesterAsync();
		var date = DateTime.UtcNow.AddDays(-1);
		var earlier = await InsertJobAsync("StudentRegister", requester, date);
		var later = await InsertJobAsync("StudentRegister", requester, date.AddMinutes(1));
		var address = await InsertJobAsync("StudentRegisterWithAddress", requester, date.AddMinutes(2));
		var legacy = await InsertJobAsync("Documents", requester, date.AddMinutes(3));
		var compliance = await InsertJobAsync("IdentityExceptions", requester, date.AddMinutes(4));
		await InsertJobAsync("Admissions:Documents", requester, date.AddMinutes(5));
		await InsertJobAsync("StudentRegister", Guid.NewGuid(), date.AddMinutes(6));
		await InsertJobAsync("StudentRegister", requester, date.AddMinutes(7), Guid.NewGuid());
		using var client = HistoryClient(requester);

		var filtered = await ReadHistoryAsync(client, "?search=%20STUDENT%20REGISTER%20&reportType=StudentRegister&skipCount=1&maxResultCount=1");
		filtered.GetProperty("totalCount").GetInt32().ShouldBe(2);
		filtered.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(earlier.Id);
		var oldestFirst = await ReadHistoryAsync(client, "?reportType=StudentRegister&sorting=creationTime%20ASC&skipCount=1&maxResultCount=1");
		oldestFirst.GetProperty("totalCount").GetInt32().ShouldBe(2);
		JobIds(oldestFirst).ShouldBe(new[] { later.Id });
		var byFileName = await ReadHistoryAsync(client, "?sorting=fileName%20asc&maxResultCount=3");
		JobIds(byFileName).ShouldBe(new[] { legacy.Id, compliance.Id, earlier.Id });

		var slug = await ReadHistoryAsync(client, "?search=student-studentregisterwithaddress");
		slug.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(address.Id);
		var legacyFilter = await ReadHistoryAsync(client, "?reportType=Documents");
		legacyFilter.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(legacy.Id);
		var complianceFilter = await ReadHistoryAsync(client, "?search=Aadhaar%2FAPAAR+exception&reportType=IdentityExceptions");
		complianceFilter.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(compliance.Id);

		var unfiltered = await ReadHistoryAsync(client, "");
		unfiltered.GetProperty("totalCount").GetInt32().ShouldBe(5);
		JobIds(unfiltered).ShouldBe(new[] { compliance.Id, legacy.Id, address.Id, later.Id, earlier.Id });
	}

	[Fact]
	public async Task History_reports_completion_audit_time_even_after_an_export_expires()
	{
		var requester = await CreateRequesterAsync();
		var date = DateTime.UtcNow.AddDays(-1);
		var pending = await InsertJobAsync("Directory", requester, date);
		var completed = await InsertJobAsync("Directory", requester, date.AddMinutes(1), completed: true);
		var expired = await InsertJobAsync("AddressLabels", requester, date.AddMinutes(2), completed: true, expired: true);
		using var client = HistoryClient(requester);
		var history = await ReadHistoryAsync(client, "");
		var jobs = history.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetGuid());

		jobs[pending.Id].GetProperty("completedAt").ValueKind.ShouldBe(JsonValueKind.Null);
		completed.LastModificationTime.ShouldNotBeNull();
		jobs[completed.Id].GetProperty("completedAt").GetDateTime().ShouldBe(completed.LastModificationTime.Value);
		jobs[completed.Id].GetProperty("canDownload").GetBoolean().ShouldBeFalse();
		jobs[expired.Id].GetProperty("status").GetString().ShouldBe("Expired");
		expired.LastModificationTime.ShouldNotBeNull();
		jobs[expired.Id].GetProperty("completedAt").GetDateTime().ShouldBe(expired.LastModificationTime.Value);

		var byExpiredStatus = await ReadHistoryAsync(client, "?search=%20ExPiR%20");
		JobIds(byExpiredStatus).ShouldBe(new[] { expired.Id });
		var byCompletedStatus = await ReadHistoryAsync(client, "?search=complete");
		JobIds(byCompletedStatus).ShouldBe(new[] { completed.Id });
		var byStatus = await ReadHistoryAsync(client, "?sorting=status%20asc");
		JobIds(byStatus).ShouldBe(new[] { completed.Id, expired.Id, pending.Id });
		var byExpiry = await ReadHistoryAsync(client, "?sorting=expiresAt%20asc&maxResultCount=1");
		JobIds(byExpiry).ShouldBe(new[] { expired.Id });
	}

	private async Task<Guid> CreateRequesterAsync()
	{
		var userId = Guid.NewGuid();
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(new(userId, $"reports-{userId:N}", $"{userId:N}@example.test", TenantId));
		await unit.CompleteAsync();
		return userId;
	}

	private async Task<StudentRecordReportJob> InsertJobAsync(string type, Guid requester, DateTime createdAt,
		Guid? otherTenant = null, bool completed = false, bool expired = false)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = otherTenant ?? TenantId;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var repository = services.GetRequiredService<IRepository<StudentRecordReportJob, Guid>>();
		var job = new StudentRecordReportJob(Guid.NewGuid(), tenantId, requester, Guid.NewGuid().ToString("N"),
			type, JsonSerializer.Serialize(new StudentRecordReportInput { ReportType = type }, JsonOptions), "history-fixture",
			DateTimeOffset.UtcNow.AddDays(expired ? -1 : 1)) { CreationTime = createdAt };
		await repository.InsertAsync(job, autoSave: true);
		if (completed)
		{
			var generation = Guid.NewGuid();
			job.Start(generation, DateTimeOffset.UtcNow);
			job.Complete(generation, "history-fixture", 3);
			await repository.UpdateAsync(job, autoSave: true);
		}
		await unit.CompleteAsync();
		return job;
	}

	private HttpClient HistoryClient(Guid requester)
	{
		var client = CreateClientAs(requester);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.Students.Records_Reports.View);
		return client;
	}

	private static async Task<JsonElement> ReadHistoryAsync(HttpClient client, string query)
	{
		using var response = await client.GetAsync(Route + query);
		response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
		return await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
	}

	private static Guid[] JobIds(JsonElement history) =>
		history.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToArray();
}
