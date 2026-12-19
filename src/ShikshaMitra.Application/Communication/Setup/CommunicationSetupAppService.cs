using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Contracts.Communication.Settings;
using ShikshaMitra.Application.Contracts.Communication.Setup;
using ShikshaMitra.Groups;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.Identity;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Communication;

namespace ShikshaMitra.Application.Communication.Setup;

[Authorize, RemoteService(false)]
public class CommunicationSetupAppService(
    IAcademicYearRepository years,
    IIdentityUserRepository users,
    IUserScopeService scopes,
    IPermissionChecker permissions,
    ICommunicationSettingsAppService catalog,
    ConfiguredCommunicationChannels channels,
    IGroupRepository groups) : ApplicationService, ICommunicationSetupAppService
{
    private const string Property = "CommunicationSetupGuideProgressV1";
    private const string Review = "review";
    private static readonly Dictionary<string, string> Policies = new()
    {
        ["announcement-types"] = Permissions.Settings_AnnouncementType.View,
        ["event-types"] = Permissions.Settings_EventType.View,
        ["meeting-types"] = Permissions.Settings_MeetingType.View,
        ["notification-channels"] = Permissions.Settings_ProviderSettings.View,
        ["group-management"] = ShikshaMitraSubModulePermissions.CalendarGroupManagement
    };

    public async Task<CommunicationSetupStateDto> GetAsync(Guid academicYearId)
    {
        var (year, visible) = await LoadAsync(academicYearId);
        return await MapAsync(year, visible, Read(year));
    }

    [UnitOfWork(isTransactional: true)]
    public async Task<CommunicationSetupStateDto> SaveAsync(Guid academicYearId, CommunicationSetupProgressInput input)
    {
        var (year, visible) = await LoadAsync(academicYearId);
        if (input.ConcurrencyStamp != year.ConcurrencyStamp)
            throw new AbpDbConcurrencyException();
        if (input.DeferredKeys == null || input.DeferredKeys.Length > Policies.Count ||
            input.DeferredKeys.Length != input.DeferredKeys.Distinct(StringComparer.Ordinal).Count() ||
            input.FinishReview && input.CurrentKey != Review)
            throw new BusinessException("CommunicationSetup:InvalidProgress");
        if ((input.CurrentKey != Review && !visible.Contains(input.CurrentKey)) ||
            input.DeferredKeys.Any(key => !visible.Contains(key)))
            throw new AbpAuthorizationException();

        var previous = Read(year);
        var deferred = previous.DeferredKeys.Where(key => !visible.Contains(key))
            .Concat(input.DeferredKeys).ToArray();
        var changed = previous.CurrentKey != input.CurrentKey ||
            !previous.DeferredKeys.Order(StringComparer.Ordinal).SequenceEqual(deferred.Order(StringComparer.Ordinal));
        var progress = new Progress
        {
            CurrentKey = input.CurrentKey,
            DeferredKeys = deferred,
            ReviewedAt = input.FinishReview ? changed ? Clock.Now : previous.ReviewedAt ?? Clock.Now : changed ? null : previous.ReviewedAt,
            ReviewedBy = input.FinishReview ? changed ? CurrentUser.Id : previous.ReviewedBy ?? CurrentUser.Id : changed ? null : previous.ReviewedBy
        };

        year.SetProperty(Property, JsonSerializer.Serialize(progress));
        await years.UpdateAsync(year, autoSave: true);
        return await MapAsync(year, visible, progress);
    }

    private async Task<(AcademicYear Year, string[] Visible)> LoadAsync(Guid yearId)
    {
        if (!CurrentUser.IsAuthenticated || CurrentTenant.Id is not Guid tenantId ||
            CurrentUser.TenantId != tenantId || CurrentUser.Id is not Guid actorId)
            throw new AbpAuthorizationException();

        var user = await users.FindAsync(actorId, includeDetails: false);
        if (user?.TenantId != tenantId || !user.IsActive)
            throw new AbpAuthorizationException();

        var names = Policies.Values.Append(ShikshaMitraModulePermissions.Communication)
            .Append(ShikshaMitraSubModulePermissions.CommunicationSettings).ToArray();
        var grants = (await permissions.IsGrantedAsync(names)).Result;
        bool Granted(string name) => grants.GetValueOrDefault(name) == PermissionGrantResult.Granted;
        if (!Granted(ShikshaMitraModulePermissions.Communication) ||
            !Granted(ShikshaMitraSubModulePermissions.CommunicationSettings))
            throw new AbpAuthorizationException();
        var visible = Policies.Where(policy => Granted(policy.Value)).Select(policy => policy.Key).ToArray();
        if (visible.Length == 0)
            throw new AbpAuthorizationException();

        var year = await years.FindAsync(value => value.Id == yearId && value.TenantId == tenantId);
        var scope = await scopes.GetUserScopeAsync(actorId);
        if (year == null || (!scope.HasTenantWideScope() && !scope.AcademicYearIds.Contains(yearId)))
            throw new AbpAuthorizationException();

        return (year, visible);
    }

    private async Task<CommunicationSetupStateDto> MapAsync(AcademicYear year, string[] visible, Progress progress)
    {
        var checks = new List<CommunicationSetupCheckDto>();
        foreach (var key in visible)
        {
            var configured = key switch
            {
                "notification-channels" => (await channels.ReadAsync()).Length > 0,
                "group-management" => await groups.GetCountAsync(year.Id) > 0,
                _ => (await catalog.ListAsync(key, "active", null, 0, 1)).TotalCount > 0
            };
            checks.Add(new(key, configured));
        }

        return new()
        {
            AcademicYearId = year.Id,
            ConcurrencyStamp = year.ConcurrencyStamp,
            CurrentKey = progress.CurrentKey == Review || visible.Contains(progress.CurrentKey)
                ? progress.CurrentKey : visible[0],
            DeferredKeys = progress.DeferredKeys.Where(visible.Contains).ToArray(),
            ReviewedAt = progress.ReviewedAt,
            Checks = checks.ToArray()
        };
    }

    private static Progress Read(AcademicYear year)
    {
        if (!year.ExtraProperties.TryGetValue(Property, out var value))
            return new();
        if (value is string json && json.Length <= 4096)
        {
            try
            {
                var progress = JsonSerializer.Deserialize<Progress>(json);
                if (progress != null && progress.ReviewedAt.HasValue == progress.ReviewedBy.HasValue &&
                    progress.ReviewedBy != Guid.Empty && (progress.CurrentKey == null || progress.CurrentKey == Review ||
                    Policies.ContainsKey(progress.CurrentKey)) && progress.DeferredKeys != null &&
                    progress.DeferredKeys.Length <= Policies.Count &&
                    progress.DeferredKeys.Distinct(StringComparer.Ordinal).Count() == progress.DeferredKeys.Length &&
                    progress.DeferredKeys.All(key => key != null && Policies.ContainsKey(key)))
                    return progress;
            }
            catch (JsonException) { }
        }
        throw new BusinessException("CommunicationSetup:InvalidStoredProgress");
    }

    private sealed class Progress
    {
        public Progress() { }
        [JsonRequired] public string? CurrentKey { get; set; }
        [JsonRequired] public string[] DeferredKeys { get; set; } = [];
        [JsonRequired] public DateTime? ReviewedAt { get; set; }
        [JsonRequired] public Guid? ReviewedBy { get; set; }
    }
}
