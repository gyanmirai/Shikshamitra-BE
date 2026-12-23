using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShikshaMitra.Data;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HostTenants;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.OpenIddict.Applications;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class HostInstallation_Tests
{
	[Fact]
	public async Task Invalid_client_rolls_back_host_account_and_grants()
	{
		using var factory = new EmptyInstallationFactory();
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var configuration = services.GetRequiredService<IConfiguration>();
		configuration["ShikshaMitra:Seeders:Enabled"] = "true";
		configuration["OpenIddict:Applications:ShikshaMitra_App:RootUrl"] = "invalid-relative-url";
		var migrator = services.GetRequiredService<ShikshaMitraDbMigrationService>();
		await Should.ThrowAsync<BusinessException>(() => migrator.MigrateAsync());
		using var verify = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = services.GetRequiredService<ShikshaMitraDbContext>();
		(await db.Users.IgnoreQueryFilters().CountAsync()).ShouldBe(0);
		(await db.Set<PermissionGrant>().CountAsync()).ShouldBe(0);
		(await db.Set<OpenIddictApplication>().CountAsync()).ShouldBe(0);
		await verify.CompleteAsync();
	}

	[Fact]
	public async Task Schema_only_then_repeated_minimal_bootstrap_creates_one_host_and_no_sample_school()
	{
		using var factory = new EmptyInstallationFactory();
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var configuration = services.GetRequiredService<IConfiguration>();
		var migrator = services.GetRequiredService<ShikshaMitraDbMigrationService>();
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		await migrator.MigrateAsync();
		using (var read = units.Begin(requiresNew: true))
		{
			var db = services.GetRequiredService<ShikshaMitraDbContext>();
			(await db.Users.IgnoreQueryFilters().CountAsync()).ShouldBe(0);
			(await db.Set<OpenIddictApplication>().CountAsync()).ShouldBe(0);
			await read.CompleteAsync();
		}

		configuration["ShikshaMitra:Seeders:Enabled"] = "true";
		await migrator.MigrateAsync();
		Guid host;
		using (var edit = units.Begin(requiresNew: true))
		{
			var db = services.GetRequiredService<ShikshaMitraDbContext>();
			host = (await db.Users.IgnoreQueryFilters().SingleAsync()).Id;
			var react = await db.Set<OpenIddictApplication>().SingleAsync(c => c.ClientId == "react-bootstrap-test");
			var swagger = await db.Set<OpenIddictApplication>().SingleAsync(c => c.ClientId == "swagger-bootstrap-test");
			react.RedirectUris.ShouldBe(JsonSerializer.Serialize(new[] { "https://shikshamitra-dev.netlify.app/auth/openiddict" }));
			react.PostLogoutRedirectUris.ShouldBe(JsonSerializer.Serialize(new[] { "https://shikshamitra-dev.netlify.app/login" }));
			swagger.RedirectUris.ShouldBe(JsonSerializer.Serialize(new[] { "https://stage-api.gyanmirai.in/swagger/oauth2-redirect.html" }));
			var grant = await db.Set<PermissionGrant>().SingleAsync(g => g.TenantId == null &&
				g.ProviderName == "R" && g.ProviderKey == "admin" && g.Name == HostTenantConsts.ManageStatusPermission);
			db.Remove(grant);
			var client = await db.Set<OpenIddictApplication>().SingleAsync(c => c.ClientId == "host-bootstrap-test");
			client.Permissions = "[]";
			await db.SaveChangesAsync();
			await edit.CompleteAsync();
		}

		configuration["ShikshaMitra:HostAdmin:Password"] = null;
		configuration["ShikshaMitra:Seeders:Profile"] = null;
		configuration["SeedTestLogins"] = "true";
		await migrator.MigrateAsync();
		await services.GetRequiredService<ShikshaMitraSeederContributor>().SeedAsync(new DataSeedContext());
		using var verify = units.Begin(requiresNew: true);
		var saved = services.GetRequiredService<ShikshaMitraDbContext>();
		var user = await saved.Users.IgnoreQueryFilters().SingleAsync();
		user.Id.ShouldBe(host);
		user.TenantId.ShouldBeNull();
		user.UserName.ShouldBe("firsthost");
		(await saved.Tenants.IgnoreQueryFilters().CountAsync()).ShouldBe(0);
		(await saved.Set<OpenIddictApplication>().AsNoTracking().SingleAsync(c => c.ClientId == "host-bootstrap-test"))
			.Permissions.ShouldBe("[]");
		(await saved.Set<PermissionGrant>().AnyAsync(g => g.Name == HostTenantConsts.ManageStatusPermission)).ShouldBeFalse();
		await verify.CompleteAsync();
	}

	private sealed class EmptyInstallationFactory : ShikshaMitraApiTestFactory
	{
		protected override bool InitializeTestData => false;

		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
			{
				["ShikshaMitra:Seeders:Enabled"] = "false",
				["ShikshaMitra:Seeders:Profile"] = "Minimal",
				["ShikshaMitra:Seeders:ForceRerun"] = "true",
				["ShikshaMitra:HostAdmin:UserName"] = "firsthost",
				["ShikshaMitra:HostAdmin:Email"] = "firsthost@example.test",
				["ShikshaMitra:HostAdmin:Password"] = Guid.NewGuid().ToString("N") + "Aa!9",
				["OpenIddict:Applications:ShikshaMitra_App:ClientId"] = "host-bootstrap-test",
				["OpenIddict:Applications:ShikshaMitra_React_App:ClientId"] = "react-bootstrap-test",
				["OpenIddict:Applications:ShikshaMitra_React_App:RootUrl"] = "https://shikshamitra-dev.netlify.app",
				["OpenIddict:Applications:ShikshaMitra_Swagger:ClientId"] = "swagger-bootstrap-test",
				["OpenIddict:Applications:ShikshaMitra_Swagger:RootUrl"] = "https://stage-api.gyanmirai.in",
				["SeedTestLogins"] = "false"
			}));
			// The test factory already created an empty SQLite schema.
			builder.ConfigureTestServices(services => services.RemoveAll<IShikshaMitraDbSchemaMigrator>());
		}
	}
}
