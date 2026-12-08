using ShikshaMitra.Constants.Permissions;
using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.Formatting;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Volo.Abp.Validation;

namespace ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;

public class RoomTypeAppService : CrudAppService<RoomType, RoomTypeDto, Guid, PagedAndSortedResultRequestDto, CreateUpdateRoomTypeDto>, IRoomTypeAppService
{
	private readonly IRoomTypeNameLock _nameLock;

	public RoomTypeAppService(IRepository<RoomType, Guid> repository, IRoomTypeNameLock nameLock) : base(repository)
	{
		_nameLock = nameLock;
		GetPolicyName = ShikshaMitraSubmodulePermissions.InstituteSetup.RoomTypeManagement.View;
		GetListPolicyName = ShikshaMitraSubmodulePermissions.InstituteSetup.RoomTypeManagement.View;
		CreatePolicyName = ShikshaMitraSubmodulePermissions.InstituteSetup.RoomTypeManagement.Add;
		UpdatePolicyName = ShikshaMitraSubmodulePermissions.InstituteSetup.RoomTypeManagement.Add;
		DeletePolicyName = ShikshaMitraSubmodulePermissions.InstituteSetup.RoomTypeManagement.Delete;
	}

	[UnitOfWork(isTransactional: true)]
	public override async Task<RoomTypeDto> CreateAsync(CreateUpdateRoomTypeDto input)
	{
		await CheckCreatePolicyAsync();
		await _nameLock.AcquireAsync();
		var rules = await LazyServiceProvider.LazyGetRequiredService<InstituteFieldFormattingStore>().GetAsync("roomTypes");
		input.RoomTypeName = InstituteFieldFormattingCatalog.Required(rules, "roomTypeName", input.RoomTypeName, RoomTypeConsts.MaxRoomTypeLength).Trim();
		input.ShortName = InstituteFieldFormattingCatalog.Required(rules, "shortName", input.ShortName, RoomTypeConsts.MaxShortNameLength);
		await CheckNameAvailableAsync(input.RoomTypeName);
		return await base.CreateAsync(input);
	}

	[UnitOfWork(isTransactional: true)]
	public override async Task<RoomTypeDto> UpdateAsync(Guid id, CreateUpdateRoomTypeDto input)
	{
		await CheckUpdatePolicyAsync();
		await _nameLock.AcquireAsync();
		return await base.UpdateAsync(id, input);
	}

	protected override async Task MapToEntityAsync(CreateUpdateRoomTypeDto input, RoomType entity)
	{
		input.RoomTypeName = input.RoomTypeName.Trim();
		if (!string.Equals(input.RoomTypeName, entity.RoomTypeName.Trim(), StringComparison.OrdinalIgnoreCase))
			await CheckNameAvailableAsync(input.RoomTypeName, entity.Id);

		await base.MapToEntityAsync(input, entity);
	}

	private async Task CheckNameAvailableAsync(string name, Guid? excludedId = null)
	{
		var tenantId = CurrentTenant.Id;
		var query = await Repository.GetQueryableAsync();
		var names = await AsyncExecuter.ToListAsync(query
			.Where(type => type.TenantId == tenantId && type.Id != excludedId)
			.Select(type => type.RoomTypeName));
		if (names.Any(existing => string.Equals(existing.Trim(), name, StringComparison.OrdinalIgnoreCase)))
			throw new AbpValidationException([
				new ValidationResult("Room type already exists.", [nameof(CreateUpdateRoomTypeDto.RoomTypeName)])
			]);
	}
}
