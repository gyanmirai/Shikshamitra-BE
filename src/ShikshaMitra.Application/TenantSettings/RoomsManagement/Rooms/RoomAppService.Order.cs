using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using Volo.Abp;
using Volo.Abp.Uow;

namespace ShikshaMitra.TenantSettings.RoomsManagement.Rooms;

public partial class RoomAppService
{
	[UnitOfWork(isTransactional: true)]
	public virtual async Task ReorderFloorRoomsAsync(Guid buildingId, Guid floorId, ReorderFloorRoomsDto input)
	{
		await CheckUpdatePolicyAsync();
		await Capacity.LockBuildingAsync(buildingId);
		await ValidateFloorBelongsToBuildingAsync(floorId, buildingId);

		var tenantId = CurrentTenant.Id;
		var query = (await Repository.GetQueryableAsync()).Where(room => room.TenantId == tenantId
			&& room.BuildingId == buildingId && room.FloorId == floorId);
		var rooms = await AsyncExecuter.ToListAsync(query.OrderBy(room => room.FloorSortOrder ?? int.MaxValue)
			.ThenByDescending(room => room.CreationTime).ThenBy(room => room.Id).Take(FloorConsts.MaxTotalRoom + 1));
		var byId = rooms.ToDictionary(room => room.Id);
		if (input.RoomIds.Length != rooms.Count || !byId.Keys.ToHashSet().SetEquals(input.RoomIds))
			throw OrderChanged();

		var currentOrder = rooms.Select(room => room.Id).ToArray();
		if (currentOrder.SequenceEqual(input.RoomIds)) return;
		if (!currentOrder.SequenceEqual(input.ExpectedRoomIds)) throw OrderChanged();

		var changes = new List<Room>();
		for (var index = 0; index < input.RoomIds.Length; index++)
		{
			var room = byId[input.RoomIds[index]];
			if (room.FloorSortOrder == index) continue;
			room.SetFloorSortOrder(index);
			changes.Add(room);
		}
		await Repository.UpdateManyAsync(changes, autoSave: true);
	}

	private static UserFriendlyException OrderChanged() =>
		new("The rooms or their order changed. Close Arrange rooms, then reopen it to load the latest order.");
}
