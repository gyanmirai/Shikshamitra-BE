using System;
using System.ComponentModel.DataAnnotations;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;

namespace ShikshaMitra.TenantSettings.RoomsManagement.Rooms;

public class ReorderFloorRoomsDto
{
	[Required, MinLength(2), MaxLength(FloorConsts.MaxTotalRoom)]
	public Guid[] RoomIds { get; set; } = [];

	[Required, MinLength(2), MaxLength(FloorConsts.MaxTotalRoom)]
	public Guid[] ExpectedRoomIds { get; set; } = [];
}
