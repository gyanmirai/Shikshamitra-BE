using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.OpenIddict;
using ShikshaMitra.Security.Permissions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Security;

public sealed class SchoolClaimsFactory : ShikshaMitraApiTestFactory
{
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
public class SchoolDynamicClaims_Tests(SchoolClaimsFactory factory) : IClassFixture<SchoolClaimsFactory>
{
	private static readonly Guid School = Guid.Parse(TestAuthHandler.TestTenantId);

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task School_identity_read_completes_its_own_unit_even_when_the_user_is_missing(bool exists)
	{
		await WithSchoolAsync(async (services, db) =>
		{
			var user = NewUser();
			if (exists)
			{
				db.Add(user);
				await db.SaveChangesAsync();
			}

			var units = services.GetRequiredService<IUnitOfWorkManager>();
			var outer = units.Current;
			var events = new List<string>();
			// Observe the real unit while its identity query is executing, before the reader disposes it.
			using var reads = new SelectCommandCapture("AbpUsers", connection: db.Database.GetDbConnection())
			{
				OnModel = _ =>
				{
					var read = units.Current;
					Assert.NotNull(read);
					Assert.NotSame(outer, read);
					Assert.False(read.Options.IsTransactional);
					read.Failed += (_, _) => events.Add("failed");
					read.OnCompleted(() =>
					{
						events.Add("completed");
						return Task.CompletedTask;
					});
				}
			};

			var principal = await RefreshAsync(services, user.Id);
			Assert.Equal(exists, principal.Identity!.IsAuthenticated);
			Assert.Same(outer, units.Current);
			Assert.Single(reads.Commands);
			Assert.Equal("completed", Assert.Single(events));
		});
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Ordinary_school_claims_match_ABP_in_one_select(bool populated)
	{
		await WithSchoolAsync(async (services, db) =>
		{
			var user = NewUser();
			if (populated)
			{
				user.Name = "First";
				user.Surname = "Last";
				user.SetPhoneNumber("5550100", true);
				user.SetEmailConfirmed(true);
				user.AddRole(NewRole(db).Id);
				user.AddRole(NewRole(db).Id);
			}
			db.Add(user);
			await db.SaveChangesAsync();

			var options = services.GetRequiredService<IOptions<AbpClaimsPrincipalFactoryOptions>>().Value;
			Assert.DoesNotContain(typeof(IdentityDynamicClaimsPrincipalContributor), options.DynamicContributors);
			Assert.Single(options.DynamicContributors, type => type == typeof(SchoolDynamicClaimsContributor));
			ClaimsPrincipal actual;
			using (var reads = new SelectCommandCapture(string.Empty, connection: db.Database.GetDbConnection()))
			{
				actual = await RefreshAsync(services, user.Id);
				var sql = Assert.Single(reads.Commands);
				Assert.DoesNotContain("PasswordHash", sql);
				Assert.DoesNotContain("SecurityStamp", sql);
			}
			Assert.Equal(Values(await NativeAsync(services, user.Id)), Values(actual));
			Assert.Equal(populated ? 2 : 0, actual.FindAll(AbpClaimTypes.Role).Count());
			Assert.Equal("preserved", actual.FindFirst("session-marker")?.Value);
		});
	}

	[Fact]
	public async Task Refresh_observes_final_role_removal_profile_changes_and_disablement()
	{
		await WithSchoolAsync(async (services, db) =>
		{
			var user = NewUser();
			var role = NewRole(db);
			user.AddRole(role.Id);
			user.Name = "Old";
			db.Add(user);
			await db.SaveChangesAsync();
			var first = await RefreshAsync(services, user.Id);
			Assert.True(first.HasClaim(AbpClaimTypes.Role, role.Name));
			user.RemoveRole(role.Id);
			user.Name = null;
			await db.SaveChangesAsync();
			var next = await services.GetRequiredService<IAbpClaimsPrincipalFactory>().CreateDynamicAsync(first);
			Assert.Empty(next.FindAll(AbpClaimTypes.Role));
			Assert.Empty(next.FindAll(AbpClaimTypes.Name));
			user.SetIsActive(false);
			await db.SaveChangesAsync();
			Assert.False((await RefreshAsync(services, user.Id)).Identity!.IsAuthenticated);
		});
	}

	[Fact]
	public async Task Absent_and_other_school_users_never_retain_token_roles()
	{
		await WithSchoolAsync(async (services, db) =>
		{
			Assert.False((await RefreshAsync(services, Guid.NewGuid())).Identity!.IsAuthenticated);
			var user = NewUser();
			db.Add(user);
			await db.SaveChangesAsync();
			var other = Guid.NewGuid();
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(other);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
			Assert.False((await RefreshAsync(services, user.Id, School)).Identity!.IsAuthenticated);
			var result = await RefreshAsync(services, user.Id, other);
			Assert.False(result.Identity!.IsAuthenticated);
			Assert.Empty(result.Claims);
		});
	}

	[Theory]
	[InlineData("user")]
	[InlineData("role")]
	[InlineData("unit")]
	public async Task Extended_identities_keep_the_native_contributor(string source)
	{
		await WithSchoolAsync(async (services, db) =>
		{
			var user = NewUser();
			var role = NewRole(db);
			var custom = new Claim(AbpClaimTypes.Name, "Custom");
			if (source == "unit")
			{
				var department = new OrganizationUnit(Guid.NewGuid(), role.Name, tenantId: School);
				department.AddRole(role.Id);
				await services.GetRequiredService<OrganizationUnitManager>().CreateAsync(department);
				user.AddOrganizationUnit(department.Id);
			}
			else
			{
				user.AddRole(role.Id);
				if (source == "user") user.AddClaim(SimpleGuidGenerator.Instance, custom);
				else role.AddClaim(SimpleGuidGenerator.Instance, custom);
			}
			db.Add(user);
			await db.SaveChangesAsync();
			var actual = await RefreshAsync(services, user.Id);
			Assert.Equal(Values(await NativeAsync(services, user.Id)), Values(actual));
			Assert.True(actual.HasClaim(AbpClaimTypes.Role, role.Name));
			if (source != "unit") Assert.True(actual.HasClaim(custom.Type, custom.Value));
		});
	}

	[Fact]
	public async Task Cancelled_school_reads_do_not_fall_back_to_token_claims()
	{
		await WithSchoolAsync(async (services, _) =>
		{
			services.GetRequiredService<IHttpContextAccessor>().HttpContext!.RequestAborted = new CancellationToken(true);
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RefreshAsync(services, Guid.NewGuid()));
		});
	}

	private async Task WithSchoolAsync(Func<IServiceProvider, AuthenticationDbContext, Task> check)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(School);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var db = await services.GetRequiredService<IDbContextProvider<AuthenticationDbContext>>().GetDbContextAsync();
		var accessor = services.GetRequiredService<IHttpContextAccessor>();
		var prior = accessor.HttpContext;
		try
		{
			accessor.HttpContext = new DefaultHttpContext { RequestServices = services };
			accessor.HttpContext.Request.Path = "/api/host/session-context";
			await check(services, db);
		}
		finally
		{
			accessor.HttpContext = prior;
		}
	}

	private static IdentityUser NewUser()
	{
		var id = Guid.NewGuid();
		return new IdentityUser(id, $"claims-{id:N}", $"{id:N}@example.invalid", School);
	}

	private static IdentityRole NewRole(AuthenticationDbContext db)
		=> db.Add(new IdentityRole(Guid.NewGuid(), $"role-{Guid.NewGuid():N}", School)).Entity;

	private static ClaimsPrincipal Subject(Guid id, Guid school) => new(new ClaimsIdentity([
		new Claim(AbpClaimTypes.UserId, id.ToString()),
		new Claim(AbpClaimTypes.TenantId, school.ToString()),
		new Claim(AbpClaimTypes.Role, "old-role"),
		new Claim(AbpClaimTypes.PhoneNumber, "old-phone"),
		new Claim("session-marker", "preserved")
	], "test", AbpClaimTypes.UserName, AbpClaimTypes.Role));

	private static Task<ClaimsPrincipal> RefreshAsync(IServiceProvider services, Guid id, Guid? school = null) =>
		services.GetRequiredService<IAbpClaimsPrincipalFactory>().CreateDynamicAsync(Subject(id, school ?? School));

	private static async Task<ClaimsPrincipal> NativeAsync(IServiceProvider services, Guid id)
	{
		var context = new AbpClaimsPrincipalContributorContext(Subject(id, School), services);
		await new IdentityDynamicClaimsPrincipalContributor().ContributeAsync(context);
		return context.ClaimsPrincipal;
	}

	private static string[] Values(ClaimsPrincipal principal) =>
		principal.Claims.Select(claim => claim.Type + "=" + claim.Value).Order(StringComparer.Ordinal).ToArray();
}
