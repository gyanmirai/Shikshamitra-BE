using System;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.Communication.Settings;
using ShikshaMitra.Infrastructure.Auth;
using Volo.Abp.Application.Dtos;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
public class CommunicationSettingsApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
    [Theory]
    [InlineData("announcement-types")]
    [InlineData("event-types")]
    [InlineData("holiday-types")]
    [InlineData("priorities")]
    public async Task Creates_validated_entries_and_replaces_an_archived_default(string kind)
    {
        var path = $"/api/communication/settings/{kind}";
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var input = new CommunicationSettingInput
        {
            Name = $"  pTM {suffix}  ",
            Description = "  Test description  ",
            BadgeColor = kind == "priorities" ? "blue" : null
        };

        using var created = await Client.PostAsJsonAsync(path, input, JsonOptions);
        created.EnsureSuccessStatusCode();
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.False(createdJson.RootElement.TryGetProperty("rank", out _));
        var first = Assert.IsType<CommunicationSettingDto>(
            await created.Content.ReadFromJsonAsync<CommunicationSettingDto>(JsonOptions));
        Assert.Equal($"PTM {char.ToUpperInvariant(suffix[0])}{suffix[1..]}", first.Name);
        Assert.Equal("Test description", first.Description);

        input.Name = $"ptm {suffix.ToUpperInvariant()}";
        using var duplicate = await Client.PostAsJsonAsync(path, input, JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        input.Name = $"aaaa replacement {suffix}";
        using var replacementResponse = await Client.PostAsJsonAsync(path, input, JsonOptions);
        replacementResponse.EnsureSuccessStatusCode();
        var second = Assert.IsType<CommunicationSettingDto>(
            await replacementResponse.Content.ReadFromJsonAsync<CommunicationSettingDto>(JsonOptions));
        using var setDefault = await Client.PostAsync($"{path}/{first.Id}/default", null);
        setDefault.EnsureSuccessStatusCode();

        using var archive = await Client.PostAsJsonAsync(
            $"{path}/{first.Id}/archive", new CommunicationArchiveInput("  End of use  "), JsonOptions);
        archive.EnsureSuccessStatusCode();

        var active = await Client.GetFromJsonAsync<PagedResultDto<CommunicationSettingDto>>(
            $"{path}?status=active&search={suffix}", JsonOptions);
        var activeEntry = Assert.Single(active!.Items);
        Assert.Equal(second.Id, activeEntry.Id);
        Assert.True(activeEntry.IsDefault);

        var archived = await Client.GetFromJsonAsync<PagedResultDto<CommunicationSettingDto>>(
            $"{path}?status=archived&search={suffix}", JsonOptions);
        Assert.Equal(first.Id, Assert.Single(archived!.Items).Id);

        using var restored = await Client.PostAsync($"{path}/{first.Id}/restore", null);
        restored.EnsureSuccessStatusCode();
        using var deleted = await Client.DeleteAsync($"{path}/{first.Id}");
        deleted.EnsureSuccessStatusCode();
    }
    [Fact]
    public async Task View_grant_is_limited_to_its_own_list_and_does_not_allow_mutations()
    {
        using var viewOnly = Factory.CreateClient();
        viewOnly.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
            "Communication.Settings.AnnouncementType.View");
        using var own = await viewOnly.GetAsync("/api/communication/settings/announcement-types");
        using var other = await viewOnly.GetAsync("/api/communication/settings/event-types");
        using var create = await viewOnly.PostAsJsonAsync("/api/communication/settings/announcement-types",
            new CommunicationSettingInput { Name = "Permission probe" }, JsonOptions);
        using var delete = await viewOnly.DeleteAsync($"/api/communication/settings/announcement-types/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
    }

    [Fact]
    public async Task Omitting_importance_on_a_legacy_draft_uses_the_configured_priority_default()
    {
        await EnsureDefaultTestUserHasTenantWideScopeAsync();
        const string priorities = "/api/communication/settings/priorities";
        var priority = await PostAndReadAsync<CommunicationSettingDto>(priorities, new CommunicationSettingInput
        {
            Name = $"Draft default {Guid.NewGuid():N}"
        });
        using var makeDefault = await Client.PostAsync($"{priorities}/{priority.Id}/default", null);
        makeDefault.EnsureSuccessStatusCode();

        var draft = await PostAndReadAsync<CommunicationCampaignDto>($"/api/notifications?academicYearId={Factory.SeededAcademicYearId}", new
        {
            title = "Notification with default priority",
            message = "No priority was supplied",
            channels = new[] { "InApp" },
            academicYearId = Factory.SeededAcademicYearId
        });

        Assert.Equal(priority.Id, draft.PriorityId);
        Assert.Equal(priority.Name, draft.PriorityName);
        using var delete = await Client.DeleteAsync($"{priorities}/{priority.Id}");
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
    }
}
