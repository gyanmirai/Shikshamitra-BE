using System;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Application.Contracts.Communication.Settings;
using ShikshaMitra.Infrastructure.Auth;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
public class CommunicationSettingsApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
    [Theory]
    [InlineData("announcement-types")]
    [InlineData("event-types")]
    [InlineData("meeting-types")]
    public async Task Creates_only_the_first_type_as_default_and_uses_the_default_action_for_changes(string kind)
    {
        var tenantId = await CreateEmptySchoolAsync();
        Client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenantId.ToString());
        var path = $"/api/communication/settings/{kind}";
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var input = new CommunicationSettingInput
        {
            Name = $"  pTM {suffix}  "
        };

        using var created = await Client.PostAsJsonAsync(path, input, JsonOptions);
        created.EnsureSuccessStatusCode();
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.False(createdJson.RootElement.TryGetProperty("rank", out _));
        var first = Assert.IsType<CommunicationSettingDto>(
            await created.Content.ReadFromJsonAsync<CommunicationSettingDto>(JsonOptions));
        Assert.Equal($"PTM {char.ToUpperInvariant(suffix[0])}{suffix[1..]}", first.Name);
        Assert.Null(first.Description);
        Assert.True(first.IsActive);
        Assert.True(first.IsDefault);

        input.Name = $"ptm {suffix.ToUpperInvariant()}";
        using var duplicate = await Client.PostAsJsonAsync(path, input, JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var second = await PostAndReadAsync<CommunicationSettingDto>(path, new
        {
            Name = $"Workshop {suffix}",
            Description = "  Test description  ",
            IsActive = false,
            IsDefault = true
        });
        Assert.True(second.IsActive);
        Assert.False(second.IsDefault);
        Assert.Equal("Test description", second.Description);
        var afterCreate = await Client.GetFromJsonAsync<PagedResultDto<CommunicationSettingDto>>(
            $"{path}?status=active&search={suffix}", JsonOptions);
        Assert.Equal(first.Id, Assert.Single(afterCreate!.Items, item => item.IsDefault).Id);

        using var update = await Client.PutAsJsonAsync($"{path}/{second.Id}", new
        {
            second.Name,
            Description = "Updated description",
            IsActive = false,
            IsDefault = true
        }, JsonOptions);
        update.EnsureSuccessStatusCode();
        var edited = Assert.IsType<CommunicationSettingDto>(
            await update.Content.ReadFromJsonAsync<CommunicationSettingDto>(JsonOptions));
        Assert.True(edited.IsActive);
        Assert.False(edited.IsDefault);
        var afterUpdate = await Client.GetFromJsonAsync<PagedResultDto<CommunicationSettingDto>>(
            $"{path}?status=active&search={suffix}", JsonOptions);
        Assert.Equal(first.Id, Assert.Single(afterUpdate!.Items, item => item.IsDefault).Id);

        using var archive = await Client.PostAsJsonAsync(
            $"{path}/{first.Id}/archive", new CommunicationArchiveInput("  End of use  "), JsonOptions);
        archive.EnsureSuccessStatusCode();

        var active = await Client.GetFromJsonAsync<PagedResultDto<CommunicationSettingDto>>(
            $"{path}?status=active&search={suffix}", JsonOptions);
        var activeEntry = Assert.Single(active!.Items);
        Assert.Equal(second.Id, activeEntry.Id);
        Assert.False(activeEntry.IsDefault);

        var archived = await Client.GetFromJsonAsync<PagedResultDto<CommunicationSettingDto>>(
            $"{path}?status=archived&search={suffix}", JsonOptions);
        var archivedEntry = Assert.Single(archived!.Items);
        Assert.Equal(first.Id, archivedEntry.Id);
        Assert.False(archivedEntry.IsDefault);

        var third = await PostAndReadAsync<CommunicationSettingDto>(path,
            new CommunicationSettingInput { Name = $"Third type {suffix}" });
        Assert.True(third.IsActive);
        Assert.False(third.IsDefault);

        using var makeArchivedDefault = await Client.PostAsync($"{path}/{first.Id}/default", null);
        Assert.Equal(HttpStatusCode.Conflict, makeArchivedDefault.StatusCode);

        using var restored = await Client.PostAsync($"{path}/{first.Id}/restore", null);
        restored.EnsureSuccessStatusCode();
        var afterRestore = await Client.GetFromJsonAsync<PagedResultDto<CommunicationSettingDto>>(
            $"{path}?status=active&search={suffix}", JsonOptions);
        Assert.Equal(first.Id, Assert.Single(afterRestore!.Items, item => item.IsDefault).Id);

        using var makeDefault = await Client.PostAsync($"{path}/{second.Id}/default", null);
        makeDefault.EnsureSuccessStatusCode();
        var afterPromotion = await GetAndReadAsync<PagedResultDto<CommunicationSettingDto>>(path);
        Assert.Equal(second.Id, Assert.Single(afterPromotion.Items, item => item.IsDefault).Id);
        using var deleted = await Client.DeleteAsync($"{path}/{first.Id}");
        deleted.EnsureSuccessStatusCode();
    }
    [Theory]
    [InlineData("AnnouncementType", "announcement-types")]
    [InlineData("MeetingType", "meeting-types")]
    public async Task View_grant_is_limited_to_its_own_list_and_does_not_allow_mutations(string permission, string kind)
    {
        using var viewOnly = Factory.CreateClient();
        viewOnly.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
            $"Communication.Settings.{permission}.View");
        using var own = await viewOnly.GetAsync($"/api/communication/settings/{kind}");
        using var other = await viewOnly.GetAsync("/api/communication/settings/event-types");
        using var create = await viewOnly.PostAsJsonAsync($"/api/communication/settings/{kind}",
            new CommunicationSettingInput { Name = "Permission probe" }, JsonOptions);
        using var delete = await viewOnly.DeleteAsync($"/api/communication/settings/{kind}/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
    }

    [Fact]
    public async Task Priority_administration_is_unavailable_while_the_priority_lookup_remains_available()
    {
        const string path = "/api/communication/settings/priorities";
        using var list = await Client.GetAsync(path);
        using var create = await Client.PostAsJsonAsync(path, new CommunicationSettingInput { Name = "Urgent" }, JsonOptions);
        using var lookup = await Client.GetAsync("/api/communication/priority-options");

        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
    }

    private async Task<Guid> CreateEmptySchoolAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenantScope = services.GetRequiredService<ICurrentTenant>().Change(null);
        using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var tenant = await services.GetRequiredService<ITenantManager>()
            .CreateAsync($"Communication settings {Guid.NewGuid():N}");
        await services.GetRequiredService<IRepository<Tenant, Guid>>().InsertAsync(tenant, autoSave: true);
        await unit.CompleteAsync();
        return tenant.Id;
    }
}
