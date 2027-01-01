using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using ShikshaMitra.Constants.Permissions;
using System.Collections.Generic;
using ShikshaMitra.TenantSettings.Formatting;
using Volo.Abp.Uow;

namespace ShikshaMitra.TenantSettings.RoomsManagement.Rooms;

public partial class RoomAppService : CrudAppService<Room, RoomDto, Guid, GetRoomListDto, CreateUpdateRoomDto>, IRoomAppService
{
	private readonly IRepository<Building, Guid> _buildingRepository;
	private readonly IRepository<Floor, Guid> _floorRepository;
	private readonly IRepository<RoomType, Guid> _roomTypeRepository;
	private readonly IRepository<RoomFeature, Guid> _featureRepository;
	private BuildingRoomCapacityManager Capacity => LazyServiceProvider.LazyGetRequiredService<BuildingRoomCapacityManager>();
	private IRoomFeatureQuery FeatureQuery => LazyServiceProvider.LazyGetRequiredService<IRoomFeatureQuery>();

	public RoomAppService(
		IRepository<Room, Guid> repository,
		IRepository<Building, Guid> buildingRepository,
		IRepository<Floor, Guid> floorRepository,
		IRepository<RoomType, Guid> roomTypeRepository,
		IRepository<RoomFeature, Guid> featureRepository) : base(repository)
	{
		_buildingRepository = buildingRepository;
		_floorRepository = floorRepository;
		_roomTypeRepository = roomTypeRepository;
		_featureRepository = featureRepository;

		// Set permission policies for CRUD operations
		GetPolicyName = ShikshaMitraSubmodulePermissions.InstituteSetup.RoomManagement.View;
		GetListPolicyName = ShikshaMitraSubmodulePermissions.InstituteSetup.RoomManagement.View;
		CreatePolicyName = ShikshaMitraSubmodulePermissions.InstituteSetup.RoomManagement.Add;
		UpdatePolicyName = ShikshaMitraSubmodulePermissions.InstituteSetup.RoomManagement.Add;
		DeletePolicyName = ShikshaMitraSubmodulePermissions.InstituteSetup.RoomManagement.Delete;
	}

	private async Task<Floor> ValidateFloorBelongsToBuildingAsync(Guid floorId, Guid buildingId)
	{
		if (floorId == Guid.Empty)
		{
			throw new UserFriendlyException("FloorId is required and cannot be empty.");
		}

		var floor = await _floorRepository.FindAsync(floorId);
		if (floor == null)
		{
			throw new UserFriendlyException($"Floor with ID {floorId} not found.");
		}

		if (floor.BuildingId != buildingId)
		{
			throw new UserFriendlyException($"Floor with ID {floorId} does not belong to the specified building.");
		}
		return floor;
	}

	protected override async Task<IQueryable<Room>> CreateFilteredQueryAsync(GetRoomListDto input)
	{
		var query = await base.CreateFilteredQueryAsync(input);

		if (input.BuildingId.HasValue)
		{
			query = query.Where(r => r.BuildingId == input.BuildingId.Value);
		}

		if (input.FloorId.HasValue)
		{
			query = query.Where(r => r.FloorId == input.FloorId.Value);
		}

		if (input.RoomTypeId.HasValue)
		{
			query = query.Where(r => r.RoomTypeId == input.RoomTypeId.Value);
		}

		return query;
	}

	public override async Task<RoomDto> GetAsync(Guid id)
	{
		await CheckGetPolicyAsync();
		var room = await Repository.GetAsync(id);
		var building = await _buildingRepository.FindAsync(room.BuildingId);
		var floor = building == null ? null : await _floorRepository.FindAsync(
			floor => floor.Id == room.FloorId && floor.BuildingId == building.Id);
		var roomType = await _roomTypeRepository.FindAsync(room.RoomTypeId);

		var dto = ObjectMapper.Map<Room, RoomDto>(room);
		dto.BuildingName = building?.BuildingName;
		dto.FloorName = floor?.FloorName;
		dto.RoomTypeName = roomType?.RoomTypeName;

		await PopulateAssignedDivisionsAsync([dto]);
		return dto;
	}

	public override async Task<PagedResultDto<RoomDto>> GetListAsync(GetRoomListDto input)
	{
		await CheckGetListPolicyAsync();
		return await ReadPageAsync(input);
	}

	[UnitOfWork(isTransactional: true)]
	public override async Task<RoomDto> CreateAsync(CreateUpdateRoomDto input)
	{
		await CheckCreatePolicyAsync();
		if (input.Features?.Count > 0) await FeatureQuery.LockCatalogueAsync(CurrentTenant.Id);
		var rules = await LazyServiceProvider.LazyGetRequiredService<InstituteFieldFormattingStore>().GetAsync("rooms");
		input.RoomName = InstituteFieldFormattingCatalog.Required(rules, "roomName", input.RoomName, RoomConsts.MaxRoomNameLength).Trim();
		var building = await Capacity.LockBuildingAsync(input.BuildingId);
		var floor = await ValidateFloorBelongsToBuildingAsync(input.FloorId, input.BuildingId);
		var roomType = await _roomTypeRepository.GetAsync(input.RoomTypeId);
		await EnsureRoomNameAvailableAsync(input.BuildingId, input.RoomName);
		await Capacity.EnsureRoomSpaceAsync(floor);

		var room = ObjectMapper.Map<CreateUpdateRoomDto, Room>(input);
		room.TenantId = CurrentTenant.Id;
		room.SetColumnLayout(input.ColumnRows, input.BenchCapacity);
		room.Features = await ResolveFeaturesAsync(input.Features);
		await ApplyImageAsync(room, input);
		await Repository.InsertAsync(room, autoSave: true);

		var dto = ObjectMapper.Map<Room, RoomDto>(room);
		dto.BuildingName = building.BuildingName;
		dto.FloorName = floor.FloorName;
		dto.RoomTypeName = roomType.RoomTypeName;

		return dto;
	}

	[UnitOfWork(isTransactional: true)]
	public override async Task<RoomDto> UpdateAsync(Guid id, CreateUpdateRoomDto input)
	{
		await CheckUpdatePolicyAsync();
		await FeatureQuery.LockCatalogueAsync(CurrentTenant.Id);
		var building = await Capacity.LockBuildingAsync(input.BuildingId);
		var divisions = LazyServiceProvider.LazyGetRequiredService<IDivisionRepository>();
		await divisions.LockRoomForAssignmentAsync(id);
		var room = await Repository.GetAsync(id);
		var previousCapacity = room.Capacity;
		var floor = await ValidateFloorBelongsToBuildingAsync(input.FloorId, input.BuildingId);
		var roomType = await _roomTypeRepository.GetAsync(input.RoomTypeId);
		input.RoomName = input.RoomName.Trim();
		if (room.BuildingId != input.BuildingId || !string.Equals(room.RoomName.Trim(), input.RoomName, StringComparison.OrdinalIgnoreCase))
			await EnsureRoomNameAvailableAsync(input.BuildingId, input.RoomName, id);
		await Capacity.EnsureRoomSpaceAsync(floor, id);
		if (room.BuildingId != input.BuildingId || room.FloorId != input.FloorId)
			room.SetFloorSortOrder(null);
		ObjectMapper.Map(input, room);
		room.SetColumnLayout(input.ColumnRows, input.BenchCapacity);
		room.Features = await ResolveFeaturesAsync(input.Features);
		await ApplyImageAsync(room, input);
		if (room.Capacity > previousCapacity)
		{
			var divisionManager = LazyServiceProvider.LazyGetRequiredService<DivisionManager>();
			await divisionManager.IncreaseStrengthForRoomAsync(id, room.Capacity);
		}
		await Repository.UpdateAsync(room, autoSave: true);

		var dto = ObjectMapper.Map<Room, RoomDto>(room);
		dto.BuildingName = building.BuildingName;
		dto.FloorName = floor.FloorName;
		dto.RoomTypeName = roomType.RoomTypeName;

		return dto;
	}

	private async Task EnsureRoomNameAvailableAsync(Guid buildingId, string name, Guid? excludedId = null)
	{
		var tenantId = CurrentTenant.Id;
		var query = await Repository.GetQueryableAsync();
		var names = await AsyncExecuter.ToListAsync(query
			.Where(room => room.TenantId == tenantId && room.BuildingId == buildingId && room.Id != excludedId)
			.Select(room => room.RoomName));
		if (names.Any(existing => string.Equals(existing.Trim(), name, StringComparison.OrdinalIgnoreCase)))
			throw new BusinessException(RoomsManagementErrorCodes.DuplicateRoomName).WithData("name", name);
	}

	public async Task<ListResultDto<RoomFeatureDto>> GetFeaturesAsync()
	{
		await CheckGetListPolicyAsync();
		var features = await _featureRepository.GetListAsync();
		return new ListResultDto<RoomFeatureDto>(features.OrderBy(x => x.CreationTime).ThenBy(x => x.Name)
			.Select(x => new RoomFeatureDto { Id = x.Id, Name = x.Name }).ToList());
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<RoomFeatureDto> CreateFeatureAsync(CreateRoomFeatureDto input)
	{
		await CheckCreatePolicyAsync();
		await FeatureQuery.LockCatalogueAsync(CurrentTenant.Id);
		var name = await FormatFeatureNameAsync(input.Name);
		var feature = new RoomFeature(GuidGenerator.Create(), CurrentTenant.Id, name);
		var existing = await _featureRepository.FindAsync(x =>
			x.TenantId == feature.TenantId && x.NormalizedName == feature.NormalizedName);
		if (existing != null) return new RoomFeatureDto { Id = existing.Id, Name = existing.Name };
		await _featureRepository.InsertAsync(feature, autoSave: true);
		return new RoomFeatureDto { Id = feature.Id, Name = feature.Name };
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<RoomFeatureDto> UpdateFeatureAsync(Guid id, CreateRoomFeatureDto input)
	{
		await CheckUpdatePolicyAsync();
		await FeatureQuery.LockCatalogueAsync(CurrentTenant.Id);
		var feature = await _featureRepository.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
		var name = await FormatFeatureNameAsync(input.Name);
		await LazyServiceProvider.LazyGetRequiredService<RoomFeatureManager>().RenameAsync(feature, name);
		return new RoomFeatureDto { Id = feature.Id, Name = feature.Name };
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task DeleteFeatureAsync(Guid id)
	{
		await CheckDeletePolicyAsync();
		await FeatureQuery.LockCatalogueAsync(CurrentTenant.Id);
		var feature = await _featureRepository.GetAsync(x => x.Id == id && x.TenantId == CurrentTenant.Id);
		await LazyServiceProvider.LazyGetRequiredService<RoomFeatureManager>().DeleteAsync(feature);
	}

	private async Task<string> FormatFeatureNameAsync(string name)
	{
		var rules = await LazyServiceProvider.LazyGetRequiredService<InstituteFieldFormattingStore>().GetAsync("rooms");
		return InstituteFieldFormattingCatalog.Required(rules, "featureName", name, RoomFeature.MaxNameLength);
	}

	private async Task<List<string>> ResolveFeaturesAsync(List<string>? names)
	{
		if (names == null || names.Count == 0) return [];
		var catalogue = await _featureRepository.GetListAsync();
		var selected = new List<string>();
		foreach (var name in names)
		{
			var feature = catalogue.Find(x => string.Equals(x.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));
			if (feature == null) throw new BusinessException("Rooms:UnknownFeature").WithData("Name", name);
			if (!selected.Contains(feature.Name)) selected.Add(feature.Name);
		}
		return selected;
	}
}
