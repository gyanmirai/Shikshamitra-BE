using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Contracts.Communication.Settings;
using ShikshaMitra.Communication.AnnouncementTypes;
using ShikshaMitra.HR.Calendar.EventTypes;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Communication;

namespace ShikshaMitra.Communication.Settings;

[Authorize]
[RemoteService(false)]
public class CommunicationSettingsAppService(
    IRepository<AnnouncementType, Guid> announcements,
    IRepository<EventType, Guid> events,
    ICommunicationSettingsLock settingsLock) : ApplicationService, ICommunicationSettingsAppService
{
    public async Task<PagedResultDto<CommunicationSettingDto>> ListAsync(
        string kind, string? status, string? search, int skipCount, int maxResultCount)
    {
        var catalog = CatalogFor(kind);
        await AuthorizationService.CheckAsync(catalog.Permissions.View);
        var keyword = search?.Trim();
        if (skipCount < 0 || maxResultCount is < 1 or > 100 || keyword?.Length > 80)
        {
            throw new BusinessException("CommunicationSettings:InvalidList");
        }

        var query = await catalog.QueryAsync();
        query = status switch
        {
            null or "all" => query,
            "active" => query.Where(x => x.IsActive),
            "archived" => query.Where(x => !x.IsActive),
            _ => throw new BusinessException("CommunicationSettings:InvalidList")
        };
        if (!string.IsNullOrEmpty(keyword))
        {
            var key = CommunicationSettingRules.Key(keyword);
            query = query.Where(x => x.NormalizedName.Contains(key));
        }
        var count = await AsyncExecuter.LongCountAsync(query);
        var entries = await AsyncExecuter.ToListAsync(query
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Skip(skipCount).Take(maxResultCount));

        return new(count, entries.Select(ToDto).ToList());
    }

    [UnitOfWork(true)]
    public async Task<CommunicationSettingDto> CreateAsync(string kind, CommunicationSettingInput input)
    {
        var catalog = await BeginWriteAsync(kind, PermissionAction.Add);
        var values = Validate(input);
        await CheckUniqueNameAsync(catalog, kind, Guid.Empty, values.Key);
        var entry = catalog.Create(values);
        entry.IsActive = true;
        entry.IsDefault = !await AsyncExecuter.AnyAsync(await catalog.QueryAsync());
        await catalog.InsertAsync(entry);
        return await ReadResultAsync(catalog, entry.Id);
    }

    [UnitOfWork(true)]
    public async Task<CommunicationSettingDto> UpdateAsync(string kind, Guid id, CommunicationSettingInput input)
    {
        var catalog = await BeginWriteAsync(kind, PermissionAction.Add);
        var entry = await catalog.GetAsync(id);
        var savedName = await AsyncExecuter.FirstAsync(
            (await catalog.QueryAsync()).Where(x => x.Id == id).Select(x => x.Name));
        var values = Validate(input, savedName);
        await CheckUniqueNameAsync(catalog, kind, id, values.Key);
        catalog.Update(entry, values);
        await catalog.SaveAsync(entry);
        return await ReadResultAsync(catalog, id);
    }

    [UnitOfWork(true)]
    public async Task ArchiveAsync(string kind, Guid id, string? reason)
    {
        var catalog = await BeginWriteAsync(kind, PermissionAction.Add);
        var entry = await catalog.GetAsync(id);
        if (!entry.IsActive) return;

        var archiveReason = CommunicationSettingRules.ArchiveReason(reason);
        entry.SetProperty(CommunicationSettingRules.ArchiveReasonProperty, archiveReason);
        entry.IsDefault = false;
        entry.IsActive = false;
        await catalog.SaveAsync(entry);
    }

    [UnitOfWork(true)]
    public async Task RestoreAsync(string kind, Guid id)
    {
        var catalog = await BeginWriteAsync(kind, PermissionAction.Add);
        var entry = await catalog.GetAsync(id);
        if (entry.IsActive) return;

        await CheckUniqueNameAsync(catalog, kind, id, entry.NormalizedName);
        entry.IsDefault = !await AsyncExecuter.AnyAsync(
            (await catalog.QueryAsync()).Where(x => x.Id != id && x.IsActive && x.IsDefault));
        entry.IsActive = true;
        entry.RemoveProperty(CommunicationSettingRules.ArchiveReasonProperty);
        await catalog.SaveAsync(entry);
    }

    [UnitOfWork(true)]
    public async Task SetDefaultAsync(string kind, Guid id)
    {
        var catalog = await BeginWriteAsync(kind, PermissionAction.Add);
        var entry = await catalog.GetAsync(id);
        if (entry.IsActive && entry.IsDefault) return;
        await MakeDefaultAsync(catalog, entry);
        await catalog.SaveAsync(entry);
    }

    private async Task MakeDefaultAsync(Catalog catalog, ICommunicationSetting entry)
    {
        if (!entry.IsActive) throw new BusinessException(CommunicationSettingRules.Archived);
        if (entry.IsDefault) return;

        var oldDefaultId = await AsyncExecuter.FirstOrDefaultAsync(
            (await catalog.QueryAsync()).Where(x => x.IsActive && x.IsDefault).Select(x => (Guid?)x.Id));
        if (oldDefaultId.HasValue)
        {
            var oldDefault = await catalog.GetAsync(oldDefaultId.Value);
            oldDefault.IsDefault = false;
            await catalog.SaveAsync(oldDefault);
        }

        entry.IsDefault = true;
    }

    [UnitOfWork(true)]
    public async Task DeleteAsync(string kind, Guid id, Guid? replacementId)
    {
        var catalog = await BeginWriteAsync(kind, PermissionAction.Delete);
        var entry = await catalog.GetAsync(id);
        if (entry.HasBeenUsed)
        {
            throw new BusinessException(CommunicationSettingRules.InUse);
        }
        if (entry.IsDefault && replacementId.HasValue)
        {
            await AuthorizationService.CheckAsync(catalog.Permissions.Add);
        }
        var replacement = await GetReplacementAsync(catalog, entry, replacementId);
        await catalog.DeleteAsync(entry);
        await ReplaceDefaultAsync(catalog, replacement);
    }

    private async Task<Catalog> BeginWriteAsync(string kind, PermissionAction action)
    {
        var catalog = CatalogFor(kind);
        await AuthorizationService.CheckAsync(action == PermissionAction.Add
            ? catalog.Permissions.Add : catalog.Permissions.Delete);
        await settingsLock.AcquireAsync(TenantId(), kind == "meeting-types" ? "event-types" : kind);
        return catalog;
    }

    private async Task<ICommunicationSetting?> GetReplacementAsync(
        Catalog catalog, ICommunicationSetting entry, Guid? replacementId)
    {
        if (!entry.IsDefault) return null;
        if (!await AsyncExecuter.AnyAsync((await catalog.QueryAsync())
            .Where(x => x.Id != entry.Id && x.IsActive))) return null;
        if (!replacementId.HasValue || replacementId == entry.Id)
        {
            throw new BusinessException(CommunicationSettingRules.ReplacementRequired);
        }
        var replacement = await catalog.GetAsync(replacementId.Value);
        if (!replacement.IsActive)
        {
            throw new BusinessException(CommunicationSettingRules.ReplacementRequired);
        }
        return replacement;
    }

    private static async Task ReplaceDefaultAsync(Catalog catalog, ICommunicationSetting? entry)
    {
        if (entry is null) return;
        entry.IsDefault = true;
        await catalog.SaveAsync(entry);
    }

    private async Task CheckUniqueNameAsync(Catalog catalog, string kind, Guid id, string key)
    {
        var tenant = TenantId();
        var exists = kind is "event-types" or "meeting-types"
            ? await events.AnyAsync(x => x.TenantId == tenant && x.Id != id && x.NormalizedName == key)
            : await AsyncExecuter.AnyAsync(
                (await catalog.QueryAsync()).Where(x => x.Id != id && x.NormalizedName == key));
        if (exists)
        {
            throw new BusinessException("CommunicationSettings:DuplicateName");
        }
    }

    private async Task<CommunicationSettingDto> ReadResultAsync(Catalog catalog, Guid id)
    {
        var entry = await AsyncExecuter.FirstAsync((await catalog.QueryAsync()).Where(x => x.Id == id));
        return ToDto(entry);
    }

    private static CommunicationSettingDto ToDto(Entry entry)
    {
        var blockedReason = entry.HasBeenUsed ? "This entry has been used and can only be archived." : null;

        return new(entry.Id, entry.Name, entry.Description, entry.IsActive, entry.IsDefault,
            !entry.HasBeenUsed, blockedReason);
    }

    private Guid TenantId() => CurrentTenant.Id
        ?? throw new BusinessException("CommunicationSettings:SchoolRequired");

    private Catalog CatalogFor(string kind)
    {
        var tenant = TenantId();
        return kind switch
        {
            "announcement-types" => new Catalog<AnnouncementType>(announcements,
                new(Permissions.Settings_AnnouncementType.View, Permissions.Settings_AnnouncementType.Add,
                    Permissions.Settings_AnnouncementType.Delete),
                x => x.TenantId == tenant && x.AcademicMediumId == null,
                x => new Entry { Id = x.Id, Name = x.AnnouncementTypeName, NormalizedName = x.NormalizedName, Description = x.Description, IsActive = x.IsActive, IsDefault = x.IsDefault, HasBeenUsed = x.HasBeenUsed },
                v => new AnnouncementType(GuidGenerator.Create(), tenant, null, v.Name, v.Description),
                (x, v) => x.Update(v.Name, v.Description, x.Color)),
            "event-types" => EventCatalog(tenant, false,
                new(Permissions.Settings_EventType.View, Permissions.Settings_EventType.Add,
                    Permissions.Settings_EventType.Delete)),
            "meeting-types" => EventCatalog(tenant, true,
                new(Permissions.Settings_MeetingType.View, Permissions.Settings_MeetingType.Add,
                    Permissions.Settings_MeetingType.Delete)),
            _ => throw new EntityNotFoundException()
        };
    }

    private Catalog EventCatalog(Guid tenant, bool isMeeting, Access permissions) =>
        new Catalog<EventType>(events, permissions,
            x => x.TenantId == tenant && x.IsMeeting == isMeeting,
            x => new Entry
            {
                Id = x.Id, Name = x.Name, NormalizedName = x.NormalizedName, Description = x.Description,
                IsActive = x.IsActive, IsDefault = x.IsDefault, HasBeenUsed = x.HasBeenUsed
            },
            v => EventType.Create(tenant, v.Name, CommunicationSettingRules.NeutralColor, v.Description, isMeeting),
            (x, v) => x.UpdateSettingDetails(v.Name, v.Description));

    private static Values Validate(CommunicationSettingInput input, string? savedName = null)
    {
        var name = input.Name == savedName && savedName is not null
            ? savedName
            : CommunicationSettingRules.Name(input.Name);
        return new(name, CommunicationSettingRules.Key(name), CommunicationSettingRules.Description(input.Description));
    }

    private enum PermissionAction { Add, Delete }
    private sealed record Access(string View, string Add, string Delete);
    private sealed record Values(string Name, string Key, string? Description);
    private sealed class Entry
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string NormalizedName { get; init; } = string.Empty;
        public string? Description { get; init; }
        public bool IsActive { get; init; }
        public bool IsDefault { get; init; }
        public bool HasBeenUsed { get; init; }
    }

    private abstract class Catalog(Access permissions)
    {
        public Access Permissions { get; } = permissions;
        public abstract Task<IQueryable<Entry>> QueryAsync();
        public abstract Task<ICommunicationSetting> GetAsync(Guid id);
        public abstract ICommunicationSetting Create(Values values);
        public abstract void Update(ICommunicationSetting entry, Values values);
        public abstract Task InsertAsync(ICommunicationSetting entry);
        public abstract Task SaveAsync(ICommunicationSetting entry);
        public abstract Task DeleteAsync(ICommunicationSetting entry);
    }

    private sealed class Catalog<TEntity>(
        IRepository<TEntity, Guid> repository, Access permissions,
        System.Linq.Expressions.Expression<Func<TEntity, bool>> scope,
        System.Linq.Expressions.Expression<Func<TEntity, Entry>> project, Func<Values, TEntity> create,
        Action<TEntity, Values> update) : Catalog(permissions) where TEntity : class, ICommunicationSetting
    {
        private async Task<IQueryable<TEntity>> ScopedAsync() => (await repository.GetQueryableAsync()).Where(scope);

        public override async Task<IQueryable<Entry>> QueryAsync() => (await ScopedAsync()).Select(project);

        public override async Task<ICommunicationSetting> GetAsync(Guid id) =>
            await repository.AsyncExecuter.FirstOrDefaultAsync((await ScopedAsync()).Where(x => x.Id == id))
            ?? throw new EntityNotFoundException(typeof(TEntity), id);

        public override ICommunicationSetting Create(Values values)
        {
            var entity = create(values);
            entity.NormalizedName = values.Key;
            return entity;
        }

        public override void Update(ICommunicationSetting entry, Values values)
        {
            update((TEntity)entry, values);
            entry.NormalizedName = values.Key;
        }

        public override Task InsertAsync(ICommunicationSetting entry) =>
            repository.InsertAsync((TEntity)entry, autoSave: true);

        public override Task SaveAsync(ICommunicationSetting entry) =>
            repository.UpdateAsync((TEntity)entry, autoSave: true);

        public override Task DeleteAsync(ICommunicationSetting entry) =>
            repository.DeleteAsync((TEntity)entry, autoSave: true);
    }
}
