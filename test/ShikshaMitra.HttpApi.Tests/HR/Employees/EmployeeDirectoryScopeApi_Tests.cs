using System;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees.Search;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Employees;

// Keep this host free of earlier sign-ins in the shared API collection.
public sealed class DirectoryReadTestFactory : ShikshaMitraApiTestFactory
{
}

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class EmployeeDirectoryScopeApi_Tests(DirectoryReadTestFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<DirectoryReadTestFactory>
{
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task School_wide_reader_pages_without_a_reporting_scan_and_loses_access_after_revocation()
	{
		var marker = $"Directory{Guid.NewGuid():N}";
		var first = await EmployeeTestHelper.CreateEmployeeAsync(Client, marker);
		var second = await EmployeeTestHelper.CreateEmployeeAsync(Client, marker);
		var userId = Guid.NewGuid();
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var assignmentId = Guid.NewGuid();
		DbConnection connection;
		using (var scope = Factory.Services.CreateScope())
		using (var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			connection = db.Database.GetDbConnection();
			var name = $"reader-{userId:N}";
			db.Add(new IdentityUser(userId, name, name + "@example.invalid", school));
			db.Add(new UserScopeAssignment(assignmentId, school, userId));
			await unit.CompleteAsync();
		}

		using var reader = Factory.CreateClient();
		reader.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, userId.ToString());
		reader.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "HR Manager");
		var url = $"/api/employees?search={marker}&pageSize=1";
		var models = new ConcurrentQueue<IModel>();
		var allModels = new ConcurrentQueue<IModel>();
		using (new SelectCommandCapture(string.Empty, connection: connection) { OnModel = allModels.Enqueue })
		using (var reads = new SelectCommandCapture("AppEmployees", connection: connection) { OnModel = models.Enqueue })
		{
			var page = await reader.GetFromJsonAsync<EmployeeListResponse>(url, JsonOptions);
			page!.TotalCount.ShouldBe(2);
			var next = await reader.GetFromJsonAsync<EmployeeListResponse>($"{url}&page=2", JsonOptions);
			page.Items.Concat(next!.Items).Select(row => row.Id).Order().ShouldBe(new[] { first.Id, second.Id }.Order());
			// One page and one count each. Neither needs to join employees against themselves.
			reads.Commands.Count.ShouldBe(4);
			foreach (var sql in reads.Commands)
				sql.Split("AppEmployees", StringSplitOptions.None).Length.ShouldBe(2);
			models.Count.ShouldBe(4);
			var directory = models.Distinct().Single();
			directory.FindEntityType(typeof(ShikshaMitra.Students.Student)).ShouldBeNull();
			foreach (var model in allModels.Distinct())
				model.FindEntityType(typeof(HrReportRun)).ShouldBeNull();
		}

		using (var scope = Factory.Services.CreateScope())
		using (var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			(await db.Set<UserScopeAssignment>().SingleAsync(row => row.Id == assignmentId)).Deactivate();
			await unit.CompleteAsync();
		}
		(await reader.GetFromJsonAsync<EmployeeListResponse>(url, JsonOptions))!.TotalCount.ShouldBe(0);
		(await reader.GetFromJsonAsync<EmployeeOptionsResponse>($"/api/employees/options?search={marker}", JsonOptions))!
			.Items.ShouldBeEmpty();
	}
}