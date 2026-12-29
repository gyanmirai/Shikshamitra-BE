using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;
using AcademicPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.InstituteSetup.AcademicSetup;

namespace ShikshaMitra.TenantSettings;

[Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class AcademicYearWriteApi_Tests(AcademicYearWriteApiFactory factory) : IClassFixture<AcademicYearWriteApiFactory>
{
	private const string Route = "/api/app/academic-year";

	[Fact]
	public async Task Picker_name_sort_and_paging_match_explicit_ascending_order()
	{
		await factory.SeedBoardAsync();
		await SetScopeAsync();
		using var client = factory.CreateClient();
		Grant(client, AcademicPermissions.Add);
		await CreateYearAsync(client);
		await CreateYearAsync(client);

		var ordered = await client.GetFromJsonAsync<PagedResultDto<AcademicYearDto>>(
			$"{Route}?Sorting=Name%20asc&MaxResultCount=2");
		ordered!.Items.Count.ShouldBe(2);
		for (var skip = 0; skip < 2; skip++)
		{
			var page = await client.GetFromJsonAsync<PagedResultDto<AcademicYearDto>>(
				$"{Route}?Sorting=name&SkipCount={skip}&MaxResultCount=1");
			page!.TotalCount.ShouldBe(ordered.TotalCount);
			page.Items.ShouldHaveSingleItem().Id.ShouldBe(ordered.Items[skip].Id);
		}
	}

	[Fact]
	public async Task Exact_actions_allow_managing_years_with_the_required_scope()
	{
		await factory.SeedBoardAsync();
		await SetScopeAsync();
		using var client = factory.CreateClient();
		Grant(client, AcademicPermissions.Add);
		var year = await CreateYearAsync(client);

		await SetScopeAsync(year.Id);
		Grant(client, AcademicPermissions.Edit);
		var updated = YearInput();
		using var update = await client.PutAsJsonAsync($"{Route}/{year.Id}", updated);
		update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
		(await ReadYearAsync(client, year.Id)).Name.ShouldBe(updated.Name);

		Grant(client, AcademicPermissions.Delete);
		using var delete = await client.DeleteAsync($"{Route}/{year.Id}");
		delete.StatusCode.ShouldBe(HttpStatusCode.NoContent, await delete.Content.ReadAsStringAsync());
		(await client.GetAsync($"{Route}/{year.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Fact]
	public async Task A_view_grant_can_read_years_but_does_not_authorize_writes()
	{
		await factory.SeedBoardAsync();
		await SetScopeAsync();
		using var client = factory.CreateClient();
		Grant(client, AcademicPermissions.Add);
		var original = await CreateYearAsync(client);

		Grant(client, AcademicPermissions.View);
		(await client.PostAsJsonAsync(Route, YearInput())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.PutAsJsonAsync($"{Route}/{original.Id}", YearInput())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.DeleteAsync($"{Route}/{original.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await ReadYearAsync(client, original.Id)).Name.ShouldBe(original.Name);
	}

	[Fact]
	public async Task Board_scope_does_not_authorize_year_writes_and_a_year_grant_cannot_extend_to_another_year()
	{
		var boardId = await factory.SeedBoardAsync();
		await SetScopeAsync();
		using var client = factory.CreateClient();
		var board = (await client.GetFromJsonAsync<EducationBoardDto>($"/api/app/education-board/{boardId}"))!;
		var original = await ReadYearAsync(client, board.AcademicYearId);
		var otherYear = await CreateYearAsync(client);
		Grant(client, AcademicPermissions.Add, AcademicPermissions.Edit, AcademicPermissions.Delete);

		await SetScopeAsync(original.Id, boardId);
		(await client.PostAsJsonAsync(Route, YearInput())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.PutAsJsonAsync($"{Route}/{original.Id}", YearInput())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.DeleteAsync($"{Route}/{original.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		await SetScopeAsync(original.Id);
		(await client.PostAsJsonAsync(Route, YearInput())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.PutAsJsonAsync($"{Route}/{otherYear.Id}", YearInput())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.DeleteAsync($"{Route}/{otherYear.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await ReadYearAsync(client, original.Id)).Name.ShouldBe(original.Name);
		(await ReadYearAsync(client, otherYear.Id)).Name.ShouldBe(otherYear.Name);
	}

	[Fact]
	public async Task Year_mutations_require_the_current_school()
	{
		await factory.SeedBoardAsync();
		await SetScopeAsync();
		var foreignYear = await SeedForeignYearAsync();
		using var owner = factory.CreateClient();
		owner.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, foreignYear.TenantId.ToString());

		using var client = factory.CreateClient();
		Grant(client, AcademicPermissions.Add, AcademicPermissions.Edit, AcademicPermissions.Delete);
		(await client.PutAsJsonAsync($"{Route}/{foreignYear.Id}", YearInput())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await client.DeleteAsync($"{Route}/{foreignYear.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await ReadYearAsync(owner, foreignYear.Id)).Name.ShouldBe(foreignYear.Name);

		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, "host");
		(await client.PostAsJsonAsync(Route, YearInput())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.PutAsJsonAsync($"{Route}/{foreignYear.Id}", YearInput())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.DeleteAsync($"{Route}/{foreignYear.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	private async Task<(Guid Id, Guid TenantId, string Name)> SeedForeignYearAsync()
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var currentTenant = services.GetRequiredService<ICurrentTenant>();
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		Tenant school;
		using (currentTenant.Change(null))
		{
			school = await services.GetRequiredService<ITenantManager>().CreateAsync("Academic year school " + Guid.NewGuid().ToString("N"));
			await services.GetRequiredService<IRepository<Tenant, Guid>>().InsertAsync(school, autoSave: true);
		}
		using var tenant = currentTenant.Change(school.Id);
		var input = YearInput();
		var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync(input.Name, input.StartYear, input.EndYear);
		await services.GetRequiredService<IAcademicYearRepository>().InsertAsync(year);
		await unit.CompleteAsync();
		return (year.Id, school.Id, year.Name);
	}

	private async Task SetScopeAsync(Guid? yearId = null, Guid? boardId = null)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.Parse(TestAuthHandler.TestUserId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var assignments = services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		await assignments.DeleteAsync(x => x.UserId == userId, autoSave: true);
		await assignments.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: userId,
			academicYearId: yearId, educationBoardId: boardId), autoSave: true);
		await services.GetRequiredService<IUserScopeService>().InvalidateUserScopeCacheAsync(userId);
		await unit.CompleteAsync();
	}

	private static void Grant(HttpClient client, params string[] permissions)
	{
		client.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, string.Join(',', permissions));
	}

	private static async Task<AcademicYearDto> CreateYearAsync(HttpClient client)
	{
		using var response = await client.PostAsJsonAsync(Route, YearInput());
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<AcademicYearDto>())!;
	}

	private static async Task<AcademicYearDto> ReadYearAsync(HttpClient client, Guid yearId) =>
		(await client.GetFromJsonAsync<AcademicYearDto>($"{Route}/{yearId}"))!;

	private static CreateUpdateAcademicYearDto YearInput() => new()
	{
		Name = $"Academic {Guid.NewGuid():N}"[..21],
		StartYear = new DateTime(2027, 4, 1, 0, 0, 0, DateTimeKind.Utc),
		EndYear = new DateTime(2028, 3, 31, 0, 0, 0, DateTimeKind.Utc)
	};
}

public class AcademicYearWriteApiFactory : AcademicSetupValidationFactory
{
	public const string PostgresConnectionVariable = "ACADEMIC_YEAR_WRITE_TEST_POSTGRES";
	protected override bool SeedHierarchyTransactionally => true;

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		var value = Environment.GetEnvironmentVariable(PostgresConnectionVariable);
		if (string.IsNullOrWhiteSpace(value))
		{
			base.ConfigureTestDatabase(services);
			return;
		}

		var connection = new NpgsqlConnectionStringBuilder(value);
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("academic_tests_write_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Academic year write tests require a fresh disposable loopback academic_tests_write_* database.");

		services.Configure<AbpDbContextOptions>(options =>
			options.Configure(context => UseTestPostgres(context, connection.ConnectionString)));
		using var database = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql(connection.ConnectionString).Options);
		// Both the bridge and the HTTP suite require an empty synthetic database.
		database.GetService<IRelationalDatabaseCreator>().CreateTables();
	}
}
