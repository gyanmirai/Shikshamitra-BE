using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.TenantSettings.RoomsManagement.Rooms;

public class RoomFeatureManager(IRepository<RoomFeature, Guid> features, IRepository<Room, Guid> rooms)
	: DomainService
{
	public async Task RenameAsync(RoomFeature feature, string name)
	{
		var previousName = feature.Name;
		if (string.Equals(previousName, name, StringComparison.Ordinal)) return;

		var normalizedName = RoomFeature.NormalizeName(name);
		if (await features.AnyAsync(x => x.TenantId == feature.TenantId
			&& x.Id != feature.Id && x.NormalizedName == normalizedName))
			throw new BusinessException(RoomsManagementErrorCodes.DuplicateRoomFeature);

		feature.SetName(name);
		var roomIds = await FindRoomIdsAsync(feature.TenantId, previousName);
		if (roomIds.Length > 0)
		{
			var assignedRooms = await rooms.GetListAsync(room =>
				room.TenantId == feature.TenantId && Enumerable.Contains(roomIds, room.Id));
			foreach (var room in assignedRooms)
			{
				if (room.Features is { } selected)
					room.Features = selected.Select(value => Matches(value, previousName) ? feature.Name : value).ToList();
			}
			await rooms.UpdateManyAsync(assignedRooms);
		}
		await features.UpdateAsync(feature);
	}

	public async Task DeleteAsync(RoomFeature feature)
	{
		if ((await FindRoomIdsAsync(feature.TenantId, feature.Name)).Length > 0)
			throw new BusinessException(RoomsManagementErrorCodes.RoomFeatureInUse);

		feature.ReleaseNameForDeletion();
		// ABP reloads the row before applying soft deletion.
		await features.UpdateAsync(feature, autoSave: true);
		await features.DeleteAsync(feature);
	}

	private async Task<Guid[]> FindRoomIdsAsync(Guid? tenantId, string name)
	{
		var query = await rooms.GetQueryableAsync();
		var assignments = await AsyncExecuter.ToListAsync(query.Where(room => room.TenantId == tenantId)
			.Select(room => new { room.Id, room.Features }));
		return assignments.Where(room => room.Features?.Any(value => Matches(value, name)) == true)
			.Select(room => room.Id).ToArray();
	}

	private static bool Matches(string? value, string name) =>
		string.Equals(value?.Trim(), name, StringComparison.OrdinalIgnoreCase);
}
