using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.Reports;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

public partial class InstituteReportApi_Tests
{
	[Fact]
	public async Task Misdirected_hierarchy_report_stays_private_after_reissue_for_the_correct_division()
	{
		var (owner, tenant, user) = await ClientAsync();
		using var ownerClient = owner;
		var (year, original, corrected) = await SeedHierarchyAsync(tenant);
		var (foreign, _, _) = await ClientAsync();
		using var foreignClient = foreign;
		using var colleague = factory.CreateClient();
		var recipient = Guid.NewGuid();
		using (var scope = factory.Services.CreateScope())
		{
			using var school = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await scope.ServiceProvider.GetRequiredService<IRepository<IdentityUser, Guid>>()
				.InsertAsync(new IdentityUser(recipient, "report-colleague", "colleague@example.test", tenant));
			await unit.CompleteAsync();
		}
		colleague.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant.ToString());
		colleague.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, recipient.ToString());
		factory.Scopes[recipient] = new UserScopeContext
		{
			TenantId = tenant, UserId = recipient, AcademicYearIds = [year], DivisionIds = [original, corrected]
		};

		var (oldId, attachment) = await IssueAsync(original);
		CheckDivision(attachment, "A");
		await CheckRecipientsAsync(oldId);

		factory.Scopes[user] = ScopeFor(corrected);
		await CheckDeniedAsync(owner, oldId);
		var (newId, replacement) = await IssueAsync(corrected);
		newId.ShouldNotBe(oldId);
		CheckDivision(replacement, "B");
		await CheckDeniedAsync(owner, oldId);
		await CheckRecipientsAsync(oldId);
		await CheckRecipientsAsync(newId);
		var revokeUrl = $"{Url}/exports/{oldId}/revoke";
		foreach (var client in new[] { colleague, foreign })
		{
			using var forbidden = await client.PostAsync(revokeUrl, null);
			forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}
		owner.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, InstituteReportPermissions.View);
		using (var forbidden = await owner.PostAsync(revokeUrl, null))
			forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		owner.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		for (var attempt = 0; attempt < 2; attempt++)
		{
			using var revoked = await owner.PostAsync(revokeUrl, null);
			revoked.StatusCode.ShouldBe(HttpStatusCode.NoContent);
		}
		using (var replacementFile = await owner.GetAsync($"{Url}/exports/{newId}/download"))
			replacementFile.StatusCode.ShouldBe(HttpStatusCode.OK);
		factory.Scopes[user] = ScopeFor(original);
		await CheckDeniedAsync(owner, oldId);
		var detail = await owner.GetFromJsonAsync<InstituteReportJobDto>($"{Url}/exports/{oldId}");
		detail!.Status.ShouldBe("Revoked");
		detail.FileName.ShouldBeNull();
		using (var scope = factory.Services.CreateScope())
		{
			using var school = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var stored = await scope.ServiceProvider.GetRequiredService<IRepository<InstituteReportJob, Guid>>().GetAsync(oldId);
			stored.BlobName.ShouldNotBeNullOrWhiteSpace();
			stored.ExpiresAt.ShouldBeGreaterThan(DateTime.UtcNow);
			await unit.CompleteAsync();
		}
		CheckDivision(attachment, "A");

		UserScopeContext ScopeFor(Guid division) => new()
		{
			TenantId = tenant, UserId = user, AcademicYearIds = [year], DivisionIds = [division]
		};

		async Task<(Guid Id, byte[] File)> IssueAsync(Guid division)
		{
			factory.Scopes[user] = ScopeFor(division);
			using var queued = await owner.PostAsJsonAsync(Url + "/exports", new InstituteReportRequest
			{
				ReportType = "academic-hierarchy", Format = "excel",
				Filters = new() { AcademicYearId = year }, Columns = ["division"]
			});
			queued.StatusCode.ShouldBe(HttpStatusCode.OK);
			var job = (await queued.Content.ReadFromJsonAsync<InstituteReportJobDto>())!;
			using (var premature = await owner.PostAsync($"{Url}/exports/{job.Id}/revoke", null))
				premature.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			using var scope = factory.Services.CreateScope();
			await scope.ServiceProvider.GetRequiredService<InstituteReportExportJob>()
				.ExecuteAsync(new() { JobId = job.Id, TenantId = tenant });
			using var download = await owner.GetAsync($"{Url}/exports/{job.Id}/download");
			download.StatusCode.ShouldBe(HttpStatusCode.OK);
			return (job.Id, await download.Content.ReadAsByteArrayAsync());
		}

		async Task CheckRecipientsAsync(Guid id)
		{
			foreach (var client in new[] { colleague, foreign })
			{
				using var detail = await client.GetAsync($"{Url}/exports/{id}");
				detail.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
				await CheckDeniedAsync(client, id);
				var history = await client.GetFromJsonAsync<List<InstituteReportJobDto>>(Url + "/exports");
				history!.ShouldBeEmpty();
			}
		}
	}

	private static async Task CheckDeniedAsync(HttpClient client, Guid id)
	{
		using var response = await client.GetAsync($"{Url}/exports/{id}/download");
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		response.Content.Headers.ContentDisposition.ShouldBeNull();
	}

	private static void CheckDivision(byte[] file, string expected)
	{
		using var stream = new MemoryStream(file);
		using var workbook = new XLWorkbook(stream);
		var sheet = workbook.Worksheets.Single();
		sheet.RowsUsed().Count().ShouldBe(2);
		sheet.ColumnsUsed().Count().ShouldBe(1);
		sheet.Cell(2, 1).GetString().ShouldBe(expected);
	}
}
