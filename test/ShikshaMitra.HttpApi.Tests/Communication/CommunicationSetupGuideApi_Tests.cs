using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Application.Contracts.Communication.Setup;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Communication;

namespace ShikshaMitra.Communication;

[Collection(InitialSetupTestCollection.Name)]
public class CommunicationSetupGuideApi_Tests(InitialSetupTestFactory factory)
{
    [Fact]
    public async Task Guide_persists_progress_checks_configuration_and_enforces_scope_and_view_grants()
    {
        var tenantId = await InAsync(null, async services =>
        {
            var tenant = await services.GetRequiredService<TenantManager>().CreateAsync($"CommunicationGuide-{Guid.NewGuid():N}");
            await services.GetRequiredService<ITenantRepository>().InsertAsync(tenant, true);
            return tenant.Id;
        });
        var (actorId, yearId, siblingId) = await InAsync(tenantId, async services =>
        {
            var actor = new IdentityUser(Guid.NewGuid(), "guide-user", "guide@example.test", tenantId);
            await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(actor, true);
            var manager = services.GetRequiredService<AcademicYearManager>();
            var years = services.GetRequiredService<IAcademicYearRepository>();
            var year = await years.InsertAsync(await manager.CreateAsync("Guide year", new(2026, 6, 1), new(2027, 5, 31)), true);
            var sibling = await years.InsertAsync(await manager.CreateAsync("Other year", new(2027, 6, 1), new(2028, 5, 31)), true);
            await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
                new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: actor.Id, academicYearId: year.Id), true);
            return (actor.Id, year.Id, sibling.Id);
        });
        var path = $"/api/communication/setup/{yearId}";
        using var client = As(tenantId, actorId);
        var initial = await ReadAsync(client, path);
        Assert.Equal(5, initial.Checks.Length);
        Assert.Contains(initial.Checks, check => check.Key == "notification-channels" && check.Configured);
        Assert.Contains(initial.Checks, check => check.Key == "announcement-types" && !check.Configured);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/communication/setup/{siblingId}")).StatusCode);

        using var created = await client.PostAsJsonAsync("/api/communication/settings/announcement-types", new { name = "School notice" });
        created.EnsureSuccessStatusCode();
        var state = await ReadAsync(client, path);
        Assert.Contains(state.Checks, check => check.Key == "announcement-types" && check.Configured);
        using var savedResponse = await client.PutAsJsonAsync(path + "/progress", new CommunicationSetupProgressInput
        {
            ConcurrencyStamp = state.ConcurrencyStamp,
            CurrentKey = "event-types",
            DeferredKeys = ["group-management"]
        });
        savedResponse.EnsureSuccessStatusCode();
        var saved = await ReadAsync(client, path);
        Assert.Equal("event-types", saved.CurrentKey);
        Assert.Equal(new[] { "group-management" }, saved.DeferredKeys);

        using var stale = await client.PutAsJsonAsync(path + "/progress", new CommunicationSetupProgressInput
        {
            ConcurrencyStamp = state.ConcurrencyStamp, CurrentKey = "review"
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var parents = new[] { ShikshaMitraModulePermissions.Communication, ShikshaMitraSubModulePermissions.CommunicationSettings };
        using var partial = As(tenantId, actorId, [.. parents, Permissions.Settings_AnnouncementType.View]);
        var limited = await ReadAsync(partial, path);
        Assert.Equal("announcement-types", Assert.Single(limited.Checks).Key);
        Assert.Empty(limited.DeferredKeys);
        Assert.Equal("announcement-types", limited.CurrentKey);

        using var forbidden = await partial.PutAsJsonAsync(path + "/progress", new CommunicationSetupProgressInput
        {
            ConcurrencyStamp = limited.ConcurrencyStamp, CurrentKey = "group-management"
        });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var review = await partial.PutAsJsonAsync(path + "/progress", new CommunicationSetupProgressInput
        {
            ConcurrencyStamp = limited.ConcurrencyStamp, CurrentKey = "review", FinishReview = true
        });
        review.EnsureSuccessStatusCode();
        var reviewed = await ReadAsync(client, path);
        Assert.NotNull(reviewed.ReviewedAt);
        Assert.Equal(new[] { "group-management" }, reviewed.DeferredKeys);

        using var addOnly = As(tenantId, actorId, [.. parents, Permissions.Settings_AnnouncementType.Add]);
        Assert.Equal(HttpStatusCode.Forbidden, (await addOnly.GetAsync(path)).StatusCode);
    }

    private HttpClient As(Guid tenantId, Guid actorId, string[]? grants = null)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenantId.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, actorId.ToString());
        if (grants != null)
            client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, string.Join(",", grants));
        return client;
    }

    private static async Task<CommunicationSetupStateDto> ReadAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return Assert.IsType<CommunicationSetupStateDto>(await response.Content.ReadFromJsonAsync<CommunicationSetupStateDto>());
    }

    private async Task<T> InAsync<T>(Guid? tenantId, Func<IServiceProvider, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
        using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var result = await action(scope.ServiceProvider);
        await unit.CompleteAsync();
        return result;
    }
}
