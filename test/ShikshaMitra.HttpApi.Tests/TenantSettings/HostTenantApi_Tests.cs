using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Autofac;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using ShikshaMitra.HostTenants;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Students.StudentDiary;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Collection(ApiTestCollection.Name), Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class HostTenantApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string Url = "/api/host/tenants";
	private const string LegacyUrl = "/api/multi-tenancy/tenants";
	private readonly Guid hostUserId = Guid.NewGuid();
	private const string Password = "New-School-Secret-29!";
	private static readonly string[] LegacyIdentityAssets = ["Logo", "Banner", "PrincipleSign"];
	private static readonly byte[] HistoricalAsset = [1, 2, 3];

	[Fact]
	public async Task Student_diary_category_list_survives_deleted_default_and_preserves_used_history()
	{
		using var host = await HostAsync();
		var tenant = await CreateAsync(host);
		Guid adminId = default;
		await InTenantAsync(tenant.Id, async services =>
		{
			adminId = (await services.GetRequiredService<IdentityUserManager>().FindByNameAsync("admin"))!.Id;
			var seeded = await services.GetRequiredService<IRepository<StudentDiaryRemarkCategory, Guid>>().GetListAsync();
			seeded.OrderBy(item => item.SortOrder).Select(item => item.Name).ToArray()
				.ShouldBe(new[] { "ID card", "Uniform", "Classroom conduct", "School rules", "Other" });
		});
		using var school = Factory.CreateClient();
		school.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant.Id.ToString());
		school.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, adminId.ToString());
		const string categoriesUrl = "/api/app/student-diary/categories";
		var initial = (await school.GetFromJsonAsync<List<StudentDiaryRemarkCategoryDto>>(categoriesUrl))!;
		initial.Count.ShouldBe(5);
		var uniform = initial.Single(item => item.Name == "Uniform");
		(await school.DeleteAsync($"{categoriesUrl}/{uniform.Id}")).IsSuccessStatusCode.ShouldBeTrue();
		var response = await school.GetAsync(categoriesUrl);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var remaining = (await response.Content.ReadFromJsonAsync<List<StudentDiaryRemarkCategoryDto>>())!;
		remaining.Count.ShouldBe(4);
		remaining.ShouldNotContain(item => item.Name == "Uniform");
		(await school.GetFromJsonAsync<List<StudentDiaryRemarkCategoryDto>>(categoriesUrl + "?includeArchived=true"))!.Count.ShouldBe(4);

		var recreated = await school.PostAsJsonAsync(categoriesUrl, new SaveStudentDiaryRemarkCategoryDto { Name = "Uniform", SortOrder = 1 });
		recreated.StatusCode.ShouldBe(HttpStatusCode.OK, await recreated.Content.ReadAsStringAsync());
		(await recreated.Content.ReadFromJsonAsync<StudentDiaryRemarkCategoryDto>())!.Id.ShouldNotBe(uniform.Id);

		var active = (await school.GetFromJsonAsync<List<StudentDiaryRemarkCategoryDto>>(categoriesUrl))!;
		foreach (var category in active)
			(await school.DeleteAsync($"{categoriesUrl}/{category.Id}")).IsSuccessStatusCode.ShouldBeTrue();
		(await school.GetFromJsonAsync<List<StudentDiaryRemarkCategoryDto>>(categoriesUrl))!.ShouldBeEmpty();
		await InTenantAsync(tenant.Id, services => services.GetRequiredService<StudentDiaryCategoryDataSeedContributor>()
			.SeedAsync(new DataSeedContext(tenant.Id)));
		(await school.GetFromJsonAsync<List<StudentDiaryRemarkCategoryDto>>(categoriesUrl + "?includeArchived=true"))!.ShouldBeEmpty();

		var newCategory = await school.PostAsJsonAsync(categoriesUrl, new SaveStudentDiaryRemarkCategoryDto { Name = "ID card" });
		newCategory.EnsureSuccessStatusCode();
		var used = (await newCategory.Content.ReadFromJsonAsync<StudentDiaryRemarkCategoryDto>())!;
		var remarkId = Guid.NewGuid();
		await InTenantAsync(tenant.Id, async services =>
			await services.GetRequiredService<IRepository<StudentDiaryRemark, Guid>>().InsertAsync(new StudentDiaryRemark(
				remarkId, tenant.Id, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null,
				new DateOnly(2026, 12, 1), used.Id, used.Name, "Test draft", "Local category reference", null, false, null), true));
		(await school.DeleteAsync($"{categoriesUrl}/{used.Id}")).IsSuccessStatusCode.ShouldBeTrue();
		(await school.GetFromJsonAsync<List<StudentDiaryRemarkCategoryDto>>(categoriesUrl))!.ShouldNotContain(item => item.Id == used.Id);
		var all = (await school.GetFromJsonAsync<List<StudentDiaryRemarkCategoryDto>>(categoriesUrl + "?includeArchived=true"))!;
		all.Single(item => item.Id == used.Id).IsArchived.ShouldBeTrue();
		await InTenantAsync(tenant.Id, async services =>
			(await services.GetRequiredService<IRepository<StudentDiaryRemark, Guid>>().GetAsync(remarkId)).CategoryLabel.ShouldBe(used.Name));
	}

	[Fact]
	public async Task Generic_tenant_reads_omit_legacy_identity_assets()
	{
		using var host = await HostAsync();
		var own = await CreateAsync(host);
		var other = await CreateAsync(host);
		await SaveLegacyIdentityAssetsAsync(own.Id);
		await SaveLegacyIdentityAssetsAsync(other.Id);
		using var school = Factory.CreateClient();
		school.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, own.Id.ToString());
		school.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "__none__");

		var detail = (await school.GetFromJsonAsync<TenantDto>($"{LegacyUrl}/{own.Id}"))!;
		AssertGenericTenant(detail, own);
		var schoolPage = (await school.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<TenantDto>>(LegacyUrl))!;
		AssertGenericTenant(schoolPage.Items.Single(), own);
		(await school.GetAsync($"{LegacyUrl}/{other.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var hostReader = HostClient(TenantManagementPermissions.Tenants.Default);
		var hostDetail = (await hostReader.GetFromJsonAsync<TenantDto>($"{LegacyUrl}/{other.Id}"))!;
		AssertGenericTenant(hostDetail, other);
		var hostPage = (await hostReader.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<TenantDto>>(
			$"{LegacyUrl}?filter={own.Name}"))!;
		AssertGenericTenant(hostPage.Items.Single(), own);
	}

	[Fact]
	public async Task Generic_tenant_updates_preserve_stored_identity_assets()
	{
		using var host = await HostAsync();
		var school = await CreateAsync(host);
		await SaveLegacyIdentityAssetsAsync(school.Id);
		var current = (await host.GetFromJsonAsync<HostTenantDto>($"{Url}/{school.Id}"))!;
		var update = new TenantUpdateDto { Name = school.Name, ConcurrencyStamp = current.ConcurrencyStamp };
		update.ExtraProperties["InstituteName"] = "Updated synthetic school";
		update.ExtraProperties["Email"] = current.Email;
		update.ExtraProperties["ContactNumber"] = current.ContactNumber;
		update.ExtraProperties["Address1"] = current.Address1;
		update.ExtraProperties["City"] = current.City;
		update.ExtraProperties["State"] = current.State;
		update.ExtraProperties["Country"] = current.Country;
		update.ExtraProperties["PostalCode"] = current.PostalCode;
		foreach (var property in LegacyIdentityAssets)
			update.ExtraProperties[property] = new byte[] { 4, 5, 6 };

		var response = await host.PutAsJsonAsync($"{LegacyUrl}/{school.Id}", update);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		await InTenantAsync(null, async services =>
		{
			var stored = await services.GetRequiredService<ITenantRepository>().GetAsync(school.Id);
			stored.Name.ShouldBe(school.Name);
			stored.GetProperty<string>("InstituteName").ShouldBe("Updated synthetic school");
			foreach (var property in LegacyIdentityAssets)
				JsonSerializer.Serialize(stored.GetProperty(property)).ShouldBe(JsonSerializer.Serialize(HistoricalAsset));
		});
		AssertGenericTenant((await response.Content.ReadFromJsonAsync<TenantDto>())!, school, "Updated synthetic school");
	}

	private Task SaveLegacyIdentityAssetsAsync(Guid id) => InTenantAsync(null, async services =>
	{
		var repository = services.GetRequiredService<ITenantRepository>();
		var tenant = await repository.GetAsync(id);
		foreach (var property in LegacyIdentityAssets)
			tenant.SetProperty(property, HistoricalAsset);
		await repository.UpdateAsync(tenant);
	});

	private static void AssertGenericTenant(TenantDto tenant, HostTenantDto expected, string? instituteName = null)
	{
		tenant.Id.ShouldBe(expected.Id);
		tenant.Name.ShouldBe(expected.Name);
		tenant.ExtraProperties["InstituteName"]?.ToString().ShouldBe(instituteName ?? expected.InstituteName);
		foreach (var property in LegacyIdentityAssets)
			tenant.ExtraProperties.ContainsKey(property).ShouldBeFalse($"{property} must stay within School Identity");
	}

	[Fact]
	public async Task View_and_update_permissions_do_not_grant_status_and_legacy_updates_cannot_bypass_audit()
	{
		using var host = await HostAsync(); var created = await CreateAsync(host);
		using var reader = HostClient(TenantManagementPermissions.Tenants.Default);
		(await reader.GetAsync(Url)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await reader.PostAsJsonAsync(Url, Input("denied"))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var editor = HostClient(TenantManagementPermissions.Tenants.Update);
		(await editor.PutAsJsonAsync($"{Url}/{created.Id}/status", Status(created, false))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var legacy = new TenantUpdateDto { Name = created.Name, ConcurrencyStamp = created.ConcurrencyStamp };
		legacy.ExtraProperties["InstituteName"] = created.InstituteName; legacy.ExtraProperties["Email"] = created.Email;
		legacy.ExtraProperties["ContactNumber"] = created.ContactNumber; legacy.ExtraProperties["Address1"] = created.Address1;
		legacy.ExtraProperties["City"] = created.City; legacy.ExtraProperties["State"] = created.State;
		legacy.ExtraProperties["Country"] = created.Country; legacy.ExtraProperties["PostalCode"] = created.PostalCode;
		legacy.ExtraProperties[HostTenantConsts.IsActiveProperty] = false;
		var response = await host.PutAsJsonAsync("/api/multi-tenancy/tenants/" + created.Id, legacy);
		response.IsSuccessStatusCode.ShouldBeFalse();
		(await response.Content.ReadAsStringAsync()).ShouldContain(HostTenantConsts.StatusReadOnly);
		(await host.GetFromJsonAsync<HostTenantDto>($"{Url}/{created.Id}"))!.IsActive.ShouldBeTrue();
	}

	[Fact]
	public async Task Host_context_search_paging_and_detail_updates_use_typed_contracts()
	{
		using var host = await HostAsync();
		var context = (await host.GetFromJsonAsync<HostSessionContextDto>("/api/host/session-context"))!;
		context.AccountMode.ShouldBe("host"); context.TenantId.ShouldBeNull(); context.CanManageTenantStatus.ShouldBeTrue();
		var requested = (await host.GetFromJsonAsync<HostSessionContextDto>("/api/host/session-context?includePermissions=true"))!;
		requested.AccountMode.ShouldBe("host");
		requested.Permissions.ShouldBeNull();
		var prefix = "search" + Guid.NewGuid().ToString("N");
		var first = await CreateAsync(host, prefix + "a"); await CreateAsync(host, prefix + "b");
		var page = (await host.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<HostTenantDto>>(
			$"{Url}?filter={prefix}&skipCount=1&maxResultCount=1&sorting=name%20asc"))!;
		page.TotalCount.ShouldBe(2); page.Items.Count.ShouldBe(1); page.Items[0].Name.ShouldBe(prefix + "b");
		var update = new UpdateHostTenantInput { InstituteName = "Renamed synthetic school", Email = "changed@example.test",
			ContactNumber = first.ContactNumber, Address1 = first.Address1, City = first.City, State = first.State,
			Country = first.Country, PostalCode = first.PostalCode, ConcurrencyStamp = first.ConcurrencyStamp };
		var saved = await host.PutAsJsonAsync($"{Url}/{first.Id}", update);
		saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		var changed = (await saved.Content.ReadFromJsonAsync<HostTenantDto>())!;
		changed.Name.ShouldBe(first.Name); changed.InstituteName.ShouldBe(update.InstituteName); changed.IsActive.ShouldBeTrue();
		(await host.PutAsJsonAsync($"{Url}/{first.Id}", update)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var search = (await host.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<HostTenantDto>>(Url + "?filter=Renamed%20synthetic"))!;
		search.Items.ShouldContain(x => x.Id == first.Id);
		search.Items.Single(x => x.Id == first.Id).InstituteName.ShouldBe(update.InstituteName);
	}

	[Fact]
	public async Task Host_creation_is_atomic_and_school_admin_has_no_host_permissions()
	{
		using var host = await HostAsync();
		var code = "rollback" + Guid.NewGuid().ToString("N");
		var input = Input(code); input.AdminPassword = "abcdefgh";
		var invalid = await host.PostAsJsonAsync(Url, input);
		invalid.IsSuccessStatusCode.ShouldBeFalse();
		await InTenantAsync(null, async services =>
		{
			(await services.GetRequiredService<ITenantRepository>().FindByNameAsync(code.ToUpperInvariant())).ShouldBeNull();
		});
		var created = await CreateAsync(host);
		created.IsActive.ShouldBeTrue(); created.Address2.ShouldBeNullOrEmpty();
		await InTenantAsync(created.Id, async services =>
		{
			var users = services.GetRequiredService<IdentityUserManager>();
			var admin = await users.FindByNameAsync("admin"); admin.ShouldNotBeNull();
			(await users.CheckPasswordAsync(admin, Password)).ShouldBeTrue();
			(await users.IsInRoleAsync(admin, "admin")).ShouldBeTrue();
			var definitions = services.GetRequiredService<IPermissionDefinitionManager>();
			(await definitions.GetAsync(HostTenantConsts.ManageStatusPermission)).MultiTenancySide.ShouldBe(MultiTenancySides.Host);
			var db = services.GetRequiredService<ShikshaMitraDbContext>();
			var grants = await db.Set<Volo.Abp.PermissionManagement.PermissionGrant>().Where(x => x.TenantId == created.Id).ToListAsync();
			grants.Any(x => x.Name == HostTenantConsts.ManageStatusPermission || x.Name == TenantManagementPermissions.Tenants.Create).ShouldBeFalse();
		});
	}

	[Fact]
	public async Task Host_actions_require_exact_grants_and_reject_tenant_and_fabricated_host_identity()
	{
		using var host = await HostAsync();
		var created = await CreateAsync(host);
		using var denied = HostClient("__none__");
		(await denied.GetAsync(Url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await denied.PostAsJsonAsync(Url, Input("denied"))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await denied.PutAsJsonAsync($"{Url}/{created.Id}/status", Status(created, false))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var school = Factory.CreateClient();
		(await school.GetAsync(Url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var forged = HostClient(); forged.DefaultRequestHeaders.Remove(TestAuthHandler.TestUserIdHeader);
		forged.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		(await forged.GetAsync(Url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var anonymous = CreateAnonymousClient();
		(await anonymous.GetAsync(Url)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		await InTenantAsync(Guid.Parse(TestAuthHandler.TestTenantId), async services =>
		{
			var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] {
				new Claim(AbpClaimTypes.UserId, TestAuthHandler.TestUserId),
				new Claim(AbpClaimTypes.TenantId, TestAuthHandler.TestTenantId), new Claim(AbpClaimTypes.Role, "super-admin") }, "test"));
			using (services.GetRequiredService<ICurrentPrincipalAccessor>().Change(principal))
				await Should.ThrowAsync<AbpAuthorizationException>(() => services.GetRequiredService<IHostTenantAppService>().GetAsync(created.Id));
		});
	}

	[Fact]
	public async Task Attendance_settings_require_host_update_and_compare_saved_values()
	{
		using var host = await HostAsync();
		var school = await CreateAsync(host);
		var zoneUrl = $"{Url}/{school.Id}/hr-attendance-time-zone";
		var zone = new UpdateHrAttendanceTimeZoneInput
		{
			ExpectedSchoolTimeZoneId = "Asia/Kolkata",
			SchoolTimeZoneId = "Asia/Dubai",
			Reason = "Verify synthetic school time zone"
		};
		using var tenantClient = Factory.CreateClient();
		(await tenantClient.PutAsJsonAsync(zoneUrl, zone)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var update = await host.PutAsJsonAsync(zoneUrl, zone);
		update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
		(await update.Content.ReadFromJsonAsync<HrAttendanceTimeZoneResponse>())!.SchoolTimeZoneId.ShouldBe("Asia/Dubai");
		var stale = await host.PutAsJsonAsync(zoneUrl, zone);
		stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await stale.Content.ReadAsStringAsync()).ShouldContain("HR:Attendance:AttendanceTimeZoneSettingChanged");

	}

	[Fact]
	public async Task New_schools_default_to_available_and_only_host_editors_can_pause_one_school()
	{
		using var host = await HostAsync();
		var first = await CreateAsync(host);
		var second = await CreateAsync(host);
		var firstUrl = $"{Url}/{first.Id}/hr-availability";
		var secondUrl = $"{Url}/{second.Id}/hr-availability";
		var productDefault = new HrAvailabilityDto(true, "productDefault", Guid.Empty);
		var pause = new UpdateHrAvailabilityInput
		{
			IsAvailable = false, ExpectedRevision = Guid.Empty, Reason = "Synthetic launch pause"
		};
		using var viewer = HostClient(TenantManagementPermissions.Tenants.Default);
		(await viewer.GetFromJsonAsync<HrAvailabilityDto>(firstUrl)).ShouldBe(productDefault);
		(await viewer.PutAsJsonAsync(firstUrl, pause)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var updateOnly = HostClient(TenantManagementPermissions.Tenants.Update);
		(await updateOnly.GetAsync(firstUrl)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await updateOnly.PutAsJsonAsync(firstUrl, pause)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var school = Factory.CreateClient();
		(await school.GetAsync(firstUrl)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await host.PutAsJsonAsync(firstUrl, new { isAvailable = false, reason = "Missing revision" }))
			.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var generic = new TenantUpdateDto { Name = first.Name, ConcurrencyStamp = first.ConcurrencyStamp };
		generic.ExtraProperties["InstituteName"] = first.InstituteName;
		generic.ExtraProperties["Email"] = first.Email;
		generic.ExtraProperties["ContactNumber"] = first.ContactNumber;
		generic.ExtraProperties["Address1"] = first.Address1;
		generic.ExtraProperties["City"] = first.City;
		generic.ExtraProperties["State"] = first.State;
		generic.ExtraProperties["Country"] = first.Country;
		generic.ExtraProperties["PostalCode"] = first.PostalCode;
		foreach (var key in new[] { HostTenantConsts.HrAvailabilityStateProperty, HostTenantConsts.HrAvailabilityRevisionProperty })
		{
			generic.ExtraProperties[key] = false;
			var rejected = await host.PutAsJsonAsync($"{LegacyUrl}/{first.Id}", generic);
			(await rejected.Content.ReadAsStringAsync()).ShouldContain(HostTenantConsts.HrAvailabilityReadOnly);
			generic.ExtraProperties.Remove(key);
		}

		var update = await host.PutAsJsonAsync(firstUrl, pause);
		update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
		var paused = (await update.Content.ReadFromJsonAsync<HrAvailabilityDto>())!;
		paused.IsAvailable.ShouldBeFalse();
		paused.Source.ShouldBe("schoolOverride");
		paused.Revision.ShouldNotBe(Guid.Empty);
		(await host.GetFromJsonAsync<HrAvailabilityDto>(secondUrl)).ShouldBe(productDefault);
		(await host.PutAsJsonAsync(firstUrl, pause)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

		var resume = await host.PutAsJsonAsync(firstUrl, new UpdateHrAvailabilityInput
		{
			IsAvailable = true, ExpectedRevision = paused.Revision, Reason = "Synthetic launch resume"
		});
		resume.StatusCode.ShouldBe(HttpStatusCode.OK, await resume.Content.ReadAsStringAsync());
		var resumed = (await resume.Content.ReadFromJsonAsync<HrAvailabilityDto>())!;
		resumed.IsAvailable.ShouldBeTrue();
		resumed.Revision.ShouldNotBe(paused.Revision);
		await InTenantAsync(null, async services =>
		{
			var history = await services.GetRequiredService<IRepository<TenantHrAvailabilityChange, Guid>>()
				.GetListAsync(change => change.TargetTenantId == first.Id);
			history.Count.ShouldBe(2);
			var firstChange = history.Single(change => change.Revision == paused.Revision);
			firstChange.CreatorId.ShouldBe(hostUserId);
			firstChange.PreviousIsOverride.ShouldBeFalse();
			firstChange.IsOverride.ShouldBeTrue();
			firstChange.Reason.ShouldBe(pause.Reason);
			history.Single(change => change.Revision == resumed.Revision).PreviousRevision.ShouldBe(paused.Revision);
		});
	}

	private const string SyntheticRoute = "SyntheticRoute";

	private static async Task<Guid> CreateRoutingSchoolAsync(IServiceProvider services, string value)
	{
		using var setup = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var tenant = await services.GetRequiredService<TenantManager>().CreateAsync($"Route{Guid.NewGuid():N}");
		tenant.SetConnectionString(SyntheticRoute, value);
		await services.GetRequiredService<ITenantRepository>().InsertAsync(tenant);
		await setup.CompleteAsync();
		return tenant.Id;
	}

	[Fact]
	public async Task Tenant_lookups_use_a_read_only_context_and_preserve_name_and_id_resolution()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var host = services.GetRequiredService<ICurrentTenant>().Change(null);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var name = $"Lookup{Guid.NewGuid():N}";
		Guid id;
		using (var setup = units.Begin(requiresNew: true, isTransactional: true))
		{
			var school = await services.GetRequiredService<TenantManager>().CreateAsync(name);
			await services.GetRequiredService<ITenantRepository>().InsertAsync(school);
			await setup.CompleteAsync();
			id = school.Id;
		}

		var store = services.GetRequiredService<ITenantStore>();
		(await store.FindAsync(name.ToUpperInvariant()))!.Id.ShouldBe(id);
		(await store.FindAsync(id))!.Name.ShouldBe(name);

		using var read = units.Begin(requiresNew: true, isTransactional: false);
		var db = await services.GetRequiredService<IDbContextProvider<AccessReadDbContext>>().GetDbContextAsync();
		var existing = await db.Tenants.SingleAsync(x => x.Id == id);
		(await db.SaveChangesAsync()).ShouldBe(0);
		db.Tenants.Remove(existing);
		Should.Throw<NotSupportedException>(() => db.SaveChanges());
		await Should.ThrowAsync<NotSupportedException>(() => db.SaveChangesAsync());
	}

	[Fact]
	public async Task Cold_school_lookup_reads_routing_and_live_status_in_a_single_host_query()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var current = services.GetRequiredService<ICurrentTenant>();
		using var host = current.Change(null);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var name = $"Cold{Guid.NewGuid():N}";
		Guid id;
		using (var setup = units.Begin(requiresNew: true, isTransactional: true))
		{
			var school = await services.GetRequiredService<TenantManager>().CreateAsync(name);
			school.SetConnectionString(SyntheticRoute, "first");
			school.SetConnectionString("OtherRoute", "second");
			await services.GetRequiredService<ITenantRepository>().InsertAsync(school);
			await setup.CompleteAsync();
			id = school.Id;
		}
		// New tenants default to active. Suspend a persisted school as the host does.
		await InTenantAsync(null, async writer =>
		{
			var repository = writer.GetRequiredService<ITenantRepository>();
			var school = await repository.GetAsync(id);
			school.SetProperty(HostTenantConsts.IsActiveProperty, false);
			await repository.UpdateAsync(school);
		});

		var store = services.GetRequiredService<ITenantStore>();
		using var read = units.Begin(requiresNew: true, isTransactional: false);
		var db = await services.GetRequiredService<IDbContextProvider<AccessReadDbContext>>().GetDbContextAsync();
		using var commands = new SelectCommandCapture("AbpTenants", connection: db.Database.GetDbConnection());
		var other = Guid.NewGuid();
		using (current.Change(other))
		{
			var configuration = await store.FindAsync(id);
			Assert.NotNull(configuration);
			Assert.False(configuration.IsActive);
			Assert.Equal(name, configuration.Name);
			Assert.Equal("first", configuration.ConnectionStrings![SyntheticRoute]);
			Assert.Equal("second", configuration.ConnectionStrings["OtherRoute"]);
			Assert.Contains("AbpTenantConnectionStrings", Assert.Single(commands.Commands));
			Assert.Equal(other, current.Id);
			commands.Commands.Clear();
			Assert.False((await store.FindAsync(id))!.IsActive);
			Assert.DoesNotContain("AbpTenantConnectionStrings", Assert.Single(commands.Commands));
		}
		await read.CompleteAsync();
	}

	[Fact]
	public async Task Cold_routing_reuses_one_store_per_unit_and_restores_the_outer_school()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var current = services.GetRequiredService<ICurrentTenant>();
		using var host = current.Change(null);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var first = await CreateRoutingSchoolAsync(services, "first");
		var second = await CreateRoutingSchoolAsync(services, "second");
		var resolver = services.GetRequiredService<IConnectionStringResolver>();
		var activations = 0;
		void Observe(IUnitOfWork unit)
		{
			// Watch only this unit's lifetime scope, leaving the real registrations and proxies intact.
			var lifetime = unit.ServiceProvider.GetRequiredService<ILifetimeScope>();
			lifetime.ResolveOperationBeginning += (_, operation) =>
				operation.ResolveOperation.ResolveRequestBeginning += (_, request) =>
					request.RequestContext.RequestCompleting += (_, completed) =>
					{
						if (completed.RequestContext.NewInstanceActivated && completed.RequestContext.Instance is TenantActivityStore)
							activations++;
					};
		}

		using var school = current.Change(first);
		using (var outer = units.Begin(requiresNew: true, isTransactional: false))
		{
			Observe(outer);
			(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("first");
			using (current.Change(second))
				(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("second");
			(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("first");
			activations.ShouldBe(1);
			using (var inner = units.Begin(requiresNew: true, isTransactional: false))
			{
				Observe(inner);
				(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("first");
				(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("first");
				activations.ShouldBe(2);
				await inner.CompleteAsync();
			}
			(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("first");
			activations.ShouldBe(2);
			await outer.CompleteAsync();
		}

		units.Current.ShouldBeNull();
		(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("first");
		units.Current.ShouldBeNull();
	}

	[Fact]
	public async Task Routing_sees_a_committed_route_change_in_the_same_unit()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var current = services.GetRequiredService<ICurrentTenant>();
		using var host = current.Change(null);
		var id = await CreateRoutingSchoolAsync(services, "original");
		var resolver = services.GetRequiredService<IConnectionStringResolver>();
		// Warm ABP's configuration cache outside the reader so it has no tracked tenant entity.
		await InTenantAsync(id, async _ => (await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("original"));
		using var school = current.Change(id);
		using var read = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("original");
		await InTenantAsync(null, async writer =>
		{
			var repository = writer.GetRequiredService<ITenantRepository>();
			var tenant = await repository.GetAsync(id, includeDetails: true);
			tenant.SetConnectionString(SyntheticRoute, "updated");
			// Update the aggregate as well as its connection child to trigger normal ABP invalidation.
			tenant.SetProperty("SyntheticRouteRevision", "updated");
			await repository.UpdateAsync(tenant);
		});
		(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("updated");
		await read.CompleteAsync();
	}

	[Fact]
	public async Task Routing_separates_schools_without_repeating_activity_checks()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var current = services.GetRequiredService<ICurrentTenant>();
		using var host = current.Change(null);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var first = await CreateRoutingSchoolAsync(services, "first");
		var second = await CreateRoutingSchoolAsync(services, "second");
		var resolver = services.GetRequiredService<IConnectionStringResolver>();
		var store = services.GetRequiredService<ITenantStore>();
		using var read = units.Begin(requiresNew: true, isTransactional: false);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		(await store.FindAsync(first))!.IsActive.ShouldBeTrue();
		(await store.FindAsync(second))!.IsActive.ShouldBeTrue();
		(await store.FindAsync(Guid.NewGuid())).ShouldBeNull();
		using var commands = new SelectCommandCapture("AbpTenants", connection: db.Database.GetDbConnection());
		using (current.Change(first))
		{
			(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("first");
			using (current.Change(second))
				(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("second");
			(await resolver.ResolveAsync(SyntheticRoute)).ShouldBe("first");
			commands.Commands.ShouldBeEmpty();

			// Each independent authorization or worker lookup still checks the live host row.
			(await store.FindAsync(first))!.IsActive.ShouldBeTrue();
			(await store.FindAsync(first))!.IsActive.ShouldBeTrue();
			commands.Commands.Count.ShouldBe(2);
		}
		current.Id.ShouldBeNull();
		await read.CompleteAsync();
	}

	[Fact]
	public async Task Status_is_audited_concurrency_protected_and_enforced_after_cache_warmup()
	{
		using var host = await HostAsync(); var created = await CreateAsync(host);
		using var school = Factory.CreateClient();
		school.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, created.Id.ToString());
		(await school.GetAsync("/api/multi-tenancy/tenants/" + created.Id)).StatusCode.ShouldBe(HttpStatusCode.OK);
		var noReason = Status(created, false); noReason.Reason = " ";
		(await host.PutAsJsonAsync($"{Url}/{created.Id}/status", noReason)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var response = await host.PutAsJsonAsync($"{Url}/{created.Id}/status", Status(created, false));
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var inactive = (await response.Content.ReadFromJsonAsync<HostTenantDto>())!;
		inactive.IsActive.ShouldBeFalse();
		var list = (await host.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<HostTenantDto>>(
			$"{Url}?filter={created.Name}"))!;
		list.Items.Single(x => x.Id == created.Id).IsActive.ShouldBeFalse();
		list.Items.Single(x => x.Id == created.Id).InstituteName.ShouldBe(created.InstituteName);
		list.Items.Single(x => x.Id == created.Id).ConcurrencyStamp.ShouldBe(inactive.ConcurrencyStamp);
		var inactiveList = (await host.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<HostTenantDto>>(
			$"{Url}?filter={created.Name}&isActive=false"))!;
		inactiveList.Items.Single(x => x.Id == created.Id).IsActive.ShouldBeFalse();
		(await host.GetFromJsonAsync<HostTenantDto>($"{Url}/{created.Id}"))!.IsActive.ShouldBeFalse();
		(await host.PutAsJsonAsync($"{Url}/{created.Id}/status", Status(created, true))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var blocked = await school.GetAsync("/api/multi-tenancy/tenants/" + created.Id);
		blocked.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await blocked.Content.ReadAsStringAsync()).ShouldContain("TENANT_INACTIVE");
		await InTenantAsync(null, async services =>
		{
			var history = await services.GetRequiredService<IRepository<TenantStatusChange, Guid>>().GetListAsync(x => x.TargetTenantId == created.Id);
			history.Count.ShouldBe(1); history[0].CreatorId.ShouldBe(hostUserId);
			history[0].PreviousStatus.ShouldBeTrue(); history[0].IsActive.ShouldBeFalse();
			history[0].Reason.ShouldBe("Contract suspended");
		});
		var activate = await host.PutAsJsonAsync($"{Url}/{created.Id}/status", Status(list.Items.Single(x => x.Id == created.Id), true));
		activate.StatusCode.ShouldBe(HttpStatusCode.OK);
		var activeList = (await host.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<HostTenantDto>>(
			$"{Url}?filter={created.Name}&isActive=true"))!;
		activeList.Items.Single(x => x.Id == created.Id).IsActive.ShouldBeTrue();
		activeList.Items.Single(x => x.Id == created.Id).InstituteName.ShouldBe(created.InstituteName);
		(await school.GetAsync("/api/multi-tenancy/tenants/" + created.Id)).StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	public async Task Deactivation_blocks_native_password_and_refresh_even_without_tenant_header()
	{
		using var host = await HostAsync(); var created = await CreateAsync(host);
		var clientId = "tenant-token-" + Guid.NewGuid().ToString("N");
		await InTenantAsync(null, async services => await services.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor {
			ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public,
			Permissions = { OpenIddictConstants.Permissions.Endpoints.Token,
				OpenIddictConstants.Permissions.GrantTypes.Password, OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
				OpenIddictConstants.Permissions.Scopes.Profile, OpenIddictConstants.Permissions.Scopes.Email,
				OpenIddictConstants.Permissions.Prefixes.Scope + "ShikshaMitra" } }));
		using var login = CreateAnonymousClient(); login.BaseAddress = new Uri("https://localhost"); login.DefaultRequestHeaders.Add("__tenant", created.Name);
		var credentials = new Dictionary<string, string> { ["client_id"] = clientId, ["grant_type"] = "password", ["username"] = "admin",
			["password"] = Password, ["scope"] = "openid profile email offline_access ShikshaMitra" };
		var initial = await login.PostAsync("/connect/token", new FormUrlEncodedContent(credentials));
		initial.StatusCode.ShouldBe(HttpStatusCode.OK, await initial.Content.ReadAsStringAsync());
		using var token = JsonDocument.Parse(await initial.Content.ReadAsStringAsync());
		(await host.PutAsJsonAsync($"{Url}/{created.Id}/status", Status(created, false))).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await login.PostAsync("/connect/token", new FormUrlEncodedContent(credentials))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		login.DefaultRequestHeaders.Remove("__tenant");
		var refresh = await login.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string> {
			["client_id"] = clientId, ["grant_type"] = "refresh_token", ["refresh_token"] = token.RootElement.GetProperty("refresh_token").GetString()! }));
		refresh.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await refresh.Content.ReadAsStringAsync());
		(await refresh.Content.ReadAsStringAsync()).ShouldContain("invalid_grant");
	}

	private async Task<HttpClient> HostAsync()
	{
		await InTenantAsync(null, async services =>
		{
			var repository = services.GetRequiredService<IIdentityUserRepository>();
			if (await repository.FindAsync(hostUserId) == null)
				await repository.InsertAsync(new IdentityUser(hostUserId, "host" + hostUserId.ToString("N"), hostUserId + "@example.test"));
		});
		return HostClient();
	}
	private HttpClient HostClient(string? grants = null)
	{
		var client = Factory.CreateClient(); client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, "host");
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, hostUserId.ToString());
		if (grants != null) client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, grants);
		return client;
	}
	private async Task InTenantAsync(Guid? tenantId, Func<IServiceProvider, Task> action)
	{
		using var scope = Factory.Services.CreateScope(); using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(scope.ServiceProvider); await unit.CompleteAsync();
	}
	private static CreateHostTenantInput Input(string code) => new() { Name = code, InstituteName = "Synthetic Host School", Email = code + "@example.test",
		ContactNumber = "9876543210", Address1 = "Synthetic Test Road", City = "Surat", State = "Gujarat", Country = "India", PostalCode = "395001",
		AdminEmailAddress = "admin@" + code + ".example.test", AdminPassword = Password };
	private async Task<HostTenantDto> CreateAsync(HttpClient host, string? code = null)
	{
		var response = await host.PostAsJsonAsync(Url, Input(code ?? "host" + Guid.NewGuid().ToString("N")));
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<HostTenantDto>())!;
	}
	private static ChangeHostTenantStatusInput Status(HostTenantDto tenant, bool active) => new() { IsActive = active, Reason = "Contract suspended", ConcurrencyStamp = tenant.ConcurrencyStamp };
}
