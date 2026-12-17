using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Calendar.Events;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Calendar.EventTypes;

/// <summary>
/// Application service for managing event types with CRUD operations
/// </summary>
[RemoteService(false)]
public class EventTypeAppService :
	CrudAppService<EventType, EventTypeDto, Guid, PagedAndSortedResultRequestDto, CreateUpdateEventTypeDto>,
	IEventTypeAppService
{
	private readonly IEventTypeRepository eventTypeRepository;
	private readonly IEventRepository eventRepository;
	private readonly ICommunicationSettingsLock settingsLock;

	public EventTypeAppService(IEventTypeRepository eventTypeRepository, IEventRepository eventRepository,
		ICommunicationSettingsLock settingsLock)
		: base(eventTypeRepository)
	{
		this.eventTypeRepository = eventTypeRepository;
		this.eventRepository = eventRepository;
		this.settingsLock = settingsLock;
		GetPolicyName = ShikshaMitraSubmodulePermissions.HR.Calendar.View;
		GetListPolicyName = ShikshaMitraSubmodulePermissions.HR.Calendar.View;
		CreatePolicyName = ShikshaMitraSubmodulePermissions.HR.Calendar.Add;
		UpdatePolicyName = ShikshaMitraSubmodulePermissions.HR.Calendar.Add;
		DeletePolicyName = ShikshaMitraSubmodulePermissions.HR.Calendar.Delete;
	}

	public Task<PagedResultDto<EventTypeDto>> GetListByNameAsync(GetEventTypeListRequestDto input) =>
		GetListAsync(input);

	protected override async Task<IQueryable<EventType>> CreateFilteredQueryAsync(PagedAndSortedResultRequestDto input)
	{
		var query = await base.CreateFilteredQueryAsync(input);
		if (input is GetEventTypeListRequestDto filter)
		{
			if (filter.ActiveOnly)
				query = query.Where(type => type.IsActive);
			if (!string.IsNullOrWhiteSpace(filter.Search))
			{
				var nameKey = CommunicationSettingRules.Key(filter.Search);
				query = query.Where(type => type.NormalizedName.Contains(nameKey));
			}
		}

		return query;
	}

	protected override IQueryable<EventType> ApplyDefaultSorting(IQueryable<EventType> query) =>
		query.OrderByDescending(type => type.IsDefault).ThenBy(type => type.Name).ThenBy(type => type.Id);

	public async Task<List<EventTypeDto>> GetAllEventTypesAsync()
	{
		await CheckGetListPolicyAsync();
		var eventTypes = await eventTypeRepository.GetListAsync(type => type.IsActive, includeDetails: false);
		return ObjectMapper.Map<List<EventType>, List<EventTypeDto>>(eventTypes);
	}

	[UnitOfWork(true)]
	public override async Task<EventTypeDto> CreateAsync(CreateUpdateEventTypeDto input)
	{
		await CheckCreatePolicyAsync();
		var tenantId = CurrentTenant.Id;
		await settingsLock.AcquireAsync(tenantId ?? Guid.Empty, "event-types");
		var name = CommunicationSettingRules.Name(input.Name);
		await CheckUniqueNameAsync(name);
		var entity = EventType.Create(tenantId, name, input.Color, CommunicationSettingRules.Description(input.Description));
		entity.IsDefault = !await eventTypeRepository.AnyAsync(type => type.IsActive && type.IsMeeting == entity.IsMeeting);
		await eventTypeRepository.InsertAsync(entity, autoSave: true);
		return ObjectMapper.Map<EventType, EventTypeDto>(entity);
	}

	[UnitOfWork(true)]
	public override async Task<EventTypeDto> UpdateAsync(Guid id, CreateUpdateEventTypeDto input)
	{
		await CheckUpdatePolicyAsync();
		var tenantId = CurrentTenant.Id;
		await settingsLock.AcquireAsync(tenantId ?? Guid.Empty, "event-types");
		var entity = await eventTypeRepository.GetAsync(id);
		var name = entity.Name == input.Name ? entity.Name : CommunicationSettingRules.Name(input.Name);
		await CheckUniqueNameAsync(name, id);
		entity.Update(color: input.Color);
		entity.UpdateSettingDetails(name, CommunicationSettingRules.Description(input.Description));
		await eventTypeRepository.UpdateAsync(entity, autoSave: true);
		return ObjectMapper.Map<EventType, EventTypeDto>(entity);
	}

	[UnitOfWork(true)]
	public override async Task DeleteAsync(Guid id)
	{
		await CheckDeletePolicyAsync();
		var tenantId = CurrentTenant.Id;
		await settingsLock.AcquireAsync(tenantId ?? Guid.Empty, "event-types");
		var entity = await eventTypeRepository.GetAsync(id);
		if (entity.IsMeeting || entity.HasBeenUsed || await eventRepository.AnyAsync(item => item.EventTypeId == id))
			throw new BusinessException(CommunicationSettingRules.InUse);
		if (entity.IsDefault && await eventTypeRepository.AnyAsync(type => type.Id != id && type.IsActive && type.IsMeeting == entity.IsMeeting))
			throw new BusinessException(CommunicationSettingRules.ReplacementRequired);

		await eventTypeRepository.DeleteAsync(entity, autoSave: true);
	}

	private async Task CheckUniqueNameAsync(string name, Guid? except = null)
	{
		var key = CommunicationSettingRules.Key(name);
		if (await eventTypeRepository.AnyAsync(type => type.NormalizedName == key && type.Id != except))
			throw new BusinessException("CommunicationSettings:DuplicateName");
	}
}
