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
using Volo.Abp.Uow;
using Xunit;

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
	[Theory]
	[InlineData("session")]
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
			db.Add(new IdentityUser(userId, name, name + "@example.invalid", school));
			await unit.CompleteAsync();
		}

		using var reader = Factory.CreateClient();
		reader.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, userId.ToString());
		reader.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Staff");
		var models = new ConcurrentQueue<IModel>();
		using var reads = new SelectCommandCapture(string.Empty, connection: connection) { OnModel = models.Enqueue };
		switch (route)
		{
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
					"/api/app/academic-year?Sorting=name&MaxResultCount=1", JsonOptions);
				Assert.True(years!.TotalCount > 0);
				Assert.NotEmpty(Assert.Single(years.Items).Name);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(route));
		}

		Assert.NotEmpty(models);
		Assert.All(models, model => Assert.Null(model.FindEntityType(typeof(HrReportRun))));
	}
}
