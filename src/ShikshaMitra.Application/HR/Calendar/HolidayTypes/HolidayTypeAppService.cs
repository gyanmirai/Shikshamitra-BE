using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Calendar.Holidays;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Calendar.HolidayTypes;

/// <summary>
/// Application service for managing HolidayType
/// </summary>
[RemoteService(false)]
public class HolidayTypeAppService : CrudAppService<HolidayType, HolidayTypeDto, Guid, GetHolidayTypeListRequestDto, CreateUpdateHolidayTypeDto>,
    IHolidayTypeAppService
{
    private readonly IHolidayTypeRepository _repository;
    private readonly IHolidayRepository _holidayRepository;
    private readonly ICommunicationSettingsLock _settingsLock;

    public HolidayTypeAppService(IHolidayTypeRepository repository, IHolidayRepository holidayRepository,
        ICommunicationSettingsLock settingsLock)
        : base(repository)
    {
        _repository = repository;
        _holidayRepository = holidayRepository;
        _settingsLock = settingsLock;
        GetPolicyName = ShikshaMitraSubmodulePermissions.HR.Calendar.View;
        GetListPolicyName = ShikshaMitraSubmodulePermissions.HR.Calendar.View;
        CreatePolicyName = ShikshaMitraSubmodulePermissions.HR.Calendar.Add;
        UpdatePolicyName = ShikshaMitraSubmodulePermissions.HR.Calendar.Add;
        DeletePolicyName = ShikshaMitraSubmodulePermissions.HR.Calendar.Delete;
    }

    /// <summary>
    /// Get paginated list of holiday types with optional filtering
    /// </summary>
    public override async Task<PagedResultDto<HolidayTypeDto>> GetListAsync(GetHolidayTypeListRequestDto input)
    {
        await CheckGetListPolicyAsync();
        var query = (await _repository.GetQueryableAsync()).WhereIf(input.ActiveOnly, type => type.IsActive);
        if (!string.IsNullOrWhiteSpace(input.Keyword))
        {
            var nameKey = CommunicationSettingRules.Key(input.Keyword);
            query = query.Where(type => type.NormalizedName.Contains(nameKey));
        }

        var totalCount = await AsyncExecuter.CountAsync(query);

        // Apply dynamic ordering
        var sortingProperty = input.Sorting ?? nameof(HolidayType.Name);
        var queryWithSort = sortingProperty switch
        {
            "creationTime" => query.OrderBy(x => x.CreationTime),
            _ => query.OrderByDescending(type => type.IsDefault).ThenBy(type => type.Name).ThenBy(type => type.Id)
        };

        var items = await AsyncExecuter.ToListAsync(
            queryWithSort
                .Skip((input.PageNumber - 1) * input.PageSize)
                .Take(input.PageSize)
        );

        return new PagedResultDto<HolidayTypeDto>(
            totalCount,
            ObjectMapper.Map<List<HolidayType>, List<HolidayTypeDto>>(items)
        );
    }

    [UnitOfWork(true)]
    public override async Task<HolidayTypeDto> CreateAsync(CreateUpdateHolidayTypeDto input)
    {
        await CheckCreatePolicyAsync();
        var tenantId = CurrentTenant.Id;
        await _settingsLock.AcquireAsync(tenantId ?? Guid.Empty, "holiday-types");
        var name = CommunicationSettingRules.Name(input.Name);
        await CheckUniqueNameAsync(name);
        var entity = HolidayType.Create(GuidGenerator.Create(), name, input.Color,
            CommunicationSettingRules.Description(input.Description), tenantId);
        entity.IsDefault = !await _repository.AnyAsync(type => type.IsActive);
        await _repository.InsertAsync(entity, autoSave: true);
        return ObjectMapper.Map<HolidayType, HolidayTypeDto>(entity);
    }

    [UnitOfWork(true)]
    public override async Task<HolidayTypeDto> UpdateAsync(Guid id, CreateUpdateHolidayTypeDto input)
    {
        await CheckUpdatePolicyAsync();
        var tenantId = CurrentTenant.Id;
        await _settingsLock.AcquireAsync(tenantId ?? Guid.Empty, "holiday-types");
        var entity = await _repository.GetAsync(id);
        var name = entity.Name == input.Name ? entity.Name : CommunicationSettingRules.Name(input.Name);
        await CheckUniqueNameAsync(name, id);
        entity.UpdateColor(input.Color);
        entity.UpdateSettingDetails(name, CommunicationSettingRules.Description(input.Description));
        await _repository.UpdateAsync(entity, autoSave: true);
        return ObjectMapper.Map<HolidayType, HolidayTypeDto>(entity);
    }

    [UnitOfWork(true)]
    public override async Task DeleteAsync(Guid id)
    {
        await CheckDeletePolicyAsync();
        var tenantId = CurrentTenant.Id;
        await _settingsLock.AcquireAsync(tenantId ?? Guid.Empty, "holiday-types");
        var entity = await _repository.GetAsync(id);
        if (entity.HasBeenUsed || await _holidayRepository.AnyAsync(item => item.HolidayTypeId == id))
            throw new BusinessException(CommunicationSettingRules.InUse);
        if (entity.IsDefault && await _repository.AnyAsync(type => type.Id != id && type.IsActive))
            throw new BusinessException(CommunicationSettingRules.ReplacementRequired);

        await _repository.DeleteAsync(entity, autoSave: true);
    }

    private async Task CheckUniqueNameAsync(string name, Guid? except = null)
    {
        var key = CommunicationSettingRules.Key(name);
        if (await _repository.AnyAsync(type => type.NormalizedName == key && type.Id != except))
            throw new BusinessException("CommunicationSettings:DuplicateName");
    }
}
