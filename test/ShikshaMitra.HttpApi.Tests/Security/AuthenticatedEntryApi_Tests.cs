using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups.AcademicYears;
using System;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Uow;
using Xunit;
using SetupPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.InstituteSetup;

namespace ShikshaMitra.Security;

public sealed class AuthenticatedEntryFactory : ShikshaMitraApiTestFactory
{
	// Exercise real permission evaluation without the general fixture assigning an employee role during setup.
	protected override bool IncludeHrFixtures => false;

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureTestServices(services =>
		{
			services.RemoveAll<IPermissionChecker>();
			services.AddTransient<IPermissionChecker, ShikshaMitraPermissionChecker>();
		});
	}
}

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Security)]
public class AuthenticatedEntryApi_Tests(AuthenticatedEntryFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<AuthenticatedEntryFactory>
{
	[Fact]
	public async Task Session_setup_requires_both_current_actions_with_or_without_the_catalogue()
	{
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.NewGuid();
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, userId.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "admin");

		await SetAsync(SetupPermissions.BasicInformation.Edit, true, create: true);
		await CheckAsync(false);
		await SetAsync(SetupPermissions.AcademicSetup.Add, true);
		await CheckAsync(true);
		await SetAsync(SetupPermissions.BasicInformation.Edit, false);
		await CheckAsync(false);

		async Task SetAsync(string permission, bool granted, bool create = false)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			if (create)
			{
				var name = $"setup-{userId:N}";
				await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(
					new IdentityUser(userId, name, name + "@example.invalid", school), autoSave: true);
			}
			await services.GetRequiredService<IPermissionManager>().SetAsync(permission, "U", userId.ToString(), granted);
			await unit.CompleteAsync();
		}

		async Task CheckAsync(bool expected)
		{
			foreach (var suffix in new[] { "?includePermissions=true", "" })
			{
				var session = await client.GetFromJsonAsync<HostSessionContextDto>("/api/host/session-context" + suffix, JsonOptions);
				Assert.Equal(expected, session!.CanManageSetup);
			}
		}
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Host_session_checks_the_account_before_returning_context(bool active)
	{
		var id = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(null))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var name = $"host-{id:N}";
			var user = new IdentityUser(id, name, name + "@example.invalid");
			user.SetIsActive(active);
			db.Add(user);
			await unit.CompleteAsync();
		}

		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, "host");
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, id.ToString());
		using var response = await client.GetAsync("/api/host/session-context");
		Assert.Equal(active ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
	}

	[Theory]
	[InlineData("session")]
	[InlineData("admin-session")]
	[InlineData("picker")]
	[InlineData("years")]
	public async Task Authenticated_school_entry_does_not_query_the_full_business_model(string route)
	{
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.NewGuid();
		DbConnection connection;
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			connection = db.Database.GetDbConnection();
			var name = $"entry-{userId:N}";
			var user = new IdentityUser(userId, name, name + "@example.invalid", school);
			if (route == "admin-session")
			{
				var admin = await db.Set<IdentityRole>().SingleOrDefaultAsync(role => role.TenantId == school && role.Name == "admin");
				if (admin == null)
				{
					admin = new IdentityRole(Guid.NewGuid(), "admin", school);
					db.Add(admin);
				}
				user.AddRole(admin.Id);
			}
			db.Add(user);
			await unit.CompleteAsync();
		}

		using var reader = Factory.CreateClient();
		reader.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, userId.ToString());
		reader.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Staff");
		var models = new ConcurrentQueue<IModel>();
		using var reads = new SelectCommandCapture(string.Empty, connection: connection) { OnModel = models.Enqueue };
		switch (route)
		{
			case "admin-session":
				var adminSession = await reader.GetFromJsonAsync<HostSessionContextDto>(
					"/api/host/session-context?includePermissions=true", JsonOptions);
				Assert.True(adminSession!.CanManageSetup);
				Assert.Contains(adminSession.Permissions!, p => p.Name == IdentityPermissions.UserLookup.Default &&
					!p.IsGranted && !p.GrantedByBuiltInAdmin);
				Assert.DoesNotContain(reads.Commands, sql => sql.Contains("UserPermissionDenies", StringComparison.Ordinal));
				break;
			case "session":
				var context = await reader.GetFromJsonAsync<HostSessionContextDto>(
					"/api/host/session-context?includePermissions=true", JsonOptions);
				Assert.Equal(school, context!.TenantId);
				Assert.NotEmpty(context.Permissions!);
				Assert.False(context.CanManageSetup);
				break;
			case "picker":
				var picker = await reader.GetFromJsonAsync<UserScopeHierarchyDto>(
					$"/api/app/user-scope/user-scope-hierarchy?userId={userId}&yearsOnly=true", JsonOptions);
				Assert.Equal(userId, picker!.UserId);
				Assert.False(picker.IsAdmin);
				Assert.DoesNotContain(reads.Commands, sql =>
					sql.Contains("AppEmployees", StringComparison.Ordinal) ||
					sql.Contains("UserScopeAssignments", StringComparison.Ordinal) ||
					sql.Contains("PasswordHash", StringComparison.Ordinal));
				Assert.Contains(picker.AccessibleHierarchy, year => year.AcademicYearId == Factory.SeededAcademicYearId);
				Assert.All(picker.AccessibleHierarchy, year =>
				{
					Assert.Empty(year.Boards);
					Assert.False(year.HasFullBoardAccess);
				});
				break;
			case "years":
				var years = await reader.GetFromJsonAsync<PagedResultDto<AcademicYearDto>>(
					"/api/app/academic-year?Sorting=name&MaxResultCount=100", JsonOptions);
				Assert.NotEmpty(years!.Items);
				Assert.Equal(years.TotalCount, years.Items.Count);
				Assert.All(years.Items, year =>
				{
					Assert.NotEmpty(year.Name);
					Assert.Equal(year.StartDate, year.StartYear);
					Assert.Equal(year.EndDate, year.EndYear);
					Assert.NotEqual(default, year.CreationTime);
				});
				var sql = Assert.Single(reads.Commands, command => command.Contains("academic_Years", StringComparison.Ordinal));
				Assert.DoesNotContain("ExtraProperties", sql);
				Assert.DoesNotContain("ConcurrencyStamp", sql);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(route));
		}

		Assert.NotEmpty(models);
		Assert.All(models, model => Assert.Null(model.FindEntityType(typeof(HrReportRun))));
	}
}
