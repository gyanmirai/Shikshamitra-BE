using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Contracts.Communication.AnnouncementTypes;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.Communication.AnnouncementTypes;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Communication;

namespace ShikshaMitra.Application.Communication.AnnouncementTypes;

[Authorize]
public class AnnouncementTypeAppService(
    IAnnouncementTypeRepository announcementTypes,
    ICommunicationSettingsLock settingsLock) : ApplicationService, IAnnouncementTypeAppService
{
    public async Task<PagedResultDto<AnnouncementTypeDto>> GetListAsync(GetAnnouncementTypeListRequestDto input)
    {
        await CheckReaderAsync();
        var items = await announcementTypes.GetByAcademicMediumAsync(
            input.AcademicMediumId, input.Search, input.SkipCount, input.MaxResultCount);
        var total = await announcementTypes.GetCountByAcademicMediumAsync(input.AcademicMediumId, input.Search);
        return new(total, items.Select(ToDto).ToList());
    }

    public async Task<AnnouncementTypeDto> GetAsync(Guid id)
    {
        await CheckReaderAsync();
        return ToDto(await announcementTypes.GetAsync(id));
    }

    [UnitOfWork(true)]
    public async Task<AnnouncementTypeDto> CreateAsync(Guid? academicMediumId, CreateUpdateAnnouncementTypeDto input)
    {
        await AuthorizationService.CheckAsync(Permissions.Settings_AnnouncementType.Add);
        var tenant = await AcquireWriteAsync();
        var name = CommunicationSettingRules.Name(input.AnnouncementType);
        // The compatibility route still accepts the old medium query; new categories belong to the school.
        await EnsureUniqueAsync(name, null, null);
        var entry = new AnnouncementType(GuidGenerator.Create(), tenant, null, name,
            CommunicationSettingRules.Description(input.Description), input.Color);
        entry.IsDefault = !await announcementTypes.AnyAsync(
            x => x.TenantId == tenant && x.AcademicMediumId == null && x.IsActive);

        await announcementTypes.InsertAsync(entry, autoSave: true);
        return ToDto(entry);
    }

    [UnitOfWork(true)]
    public async Task<AnnouncementTypeDto> UpdateAsync(Guid id, CreateUpdateAnnouncementTypeDto input)
    {
        await AuthorizationService.CheckAsync(Permissions.Settings_AnnouncementType.Add);
        await AcquireWriteAsync();
        var entry = await announcementTypes.GetAsync(id);
        var name = entry.AnnouncementTypeName == input.AnnouncementType
            ? entry.AnnouncementTypeName
            : CommunicationSettingRules.Name(input.AnnouncementType);
        await EnsureUniqueAsync(name, entry.AcademicMediumId, id);
        entry.Update(name, CommunicationSettingRules.Description(input.Description), input.Color ?? entry.Color);
        await announcementTypes.UpdateAsync(entry, autoSave: true);
        return ToDto(entry);
    }

    [UnitOfWork(true)]
    public async Task DeleteAsync(Guid id)
    {
        await AuthorizationService.CheckAsync(Permissions.Settings_AnnouncementType.Delete);
        var tenant = await AcquireWriteAsync();
        var entry = await announcementTypes.GetAsync(id);
        if (entry.HasBeenUsed) throw new BusinessException(CommunicationSettingRules.InUse);
        if (entry.IsDefault && await announcementTypes.AnyAsync(
            x => x.TenantId == tenant && x.AcademicMediumId == null && x.Id != id && x.IsActive))
        {
            throw new BusinessException(CommunicationSettingRules.ReplacementRequired);
        }
        await announcementTypes.DeleteAsync(entry, autoSave: true);
    }

    private async Task CheckReaderAsync()
    {
        if (CurrentTenant.Id == null) throw new AbpAuthorizationException();
        if (await AuthorizationService.IsGrantedAsync(Permissions.Settings_AnnouncementType.View)
            || await AuthorizationService.IsGrantedAsync(Permissions.Announcements.View)
            || await AuthorizationService.IsGrantedAsync(Permissions.Announcements.Add))
        {
            return;
        }
        throw new AbpAuthorizationException();
    }

    private async Task<Guid> AcquireWriteAsync()
    {
        var tenant = CurrentTenant.Id ?? throw new AbpAuthorizationException();
        await settingsLock.AcquireAsync(tenant, "announcement-types");
        return tenant;
    }

    private async Task EnsureUniqueAsync(string name, Guid? mediumId, Guid? excludingId)
    {
        var key = CommunicationSettingRules.Key(name);
        if (await announcementTypes.AnyAsync(x => x.AcademicMediumId == mediumId
            && x.Id != excludingId && x.NormalizedName == key))
        {
            throw new BusinessException("CommunicationSettings:DuplicateName");
        }
    }

    private static AnnouncementTypeDto ToDto(AnnouncementType entry) => new()
    {
        Id = entry.Id,
        AnnouncementType = entry.AnnouncementTypeName,
        Description = entry.Description,
        Color = entry.Color,
        IsActive = entry.IsActive,
        IsDefault = entry.IsDefault
    };
}
