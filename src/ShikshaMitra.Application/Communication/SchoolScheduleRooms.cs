using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.RoomAvailability;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication;

public class SchoolScheduleRooms(IRoomAvailabilityAppService booking, RoomConflictService conflicts,
	IRepository<Room, Guid> rooms, ICurrentTenant tenant, NotificationSchoolTimeZone schoolTime) : ITransientDependency
{
	internal async Task<List<SchoolScheduleRoom>> ListAsync(DateTime localDate) =>
		(await booking.GetAvailabilityAsync(new RoomAvailabilityFilterDto { Date = localDate.Date }))
		.Select(item => new SchoolScheduleRoom(item.RoomId, item.RoomName, item.Status)).OrderBy(item => item.Name).ToList();

	internal async Task<List<string>> CheckAsync(SchoolScheduleInput input, IReadOnlyList<SchoolScheduleSlot> dates, SchoolScheduleState? previous)
	{
		if (input.RoomId is not { } roomId || input.LocationMode == "Online") return [];
		var room = await rooms.FindAsync(roomId);
		if (room is null || room.TenantId != tenant.Id) throw SchoolScheduleRecurrence.Invalid("Choose a room from this school.");
		var zone = await schoolTime.GetAsync(default);
		var windows = dates.Select(slot => ToWindow(input, slot, zone, previous?.Reservations.GetValueOrDefault(slot.Key))).ToList();
		var session = await conflicts.CreateSessionAsync(windows);
		var issues = new List<string>();
		foreach (var window in windows)
		{
			var result = await session.CheckAsync(window);
			if (result.OverallSeverity == "critical") issues.Add($"The room has a conflict on {window.Date:dd MMM yyyy}.");
		}
		return issues;
	}

	internal async Task ReserveAsync(SchoolScheduleInput input, SchoolScheduleState state, IReadOnlyList<SchoolScheduleSlot> dates)
	{
		if (input.RoomId is null || input.LocationMode == "Online") return;
		var zone = await schoolTime.GetAsync(default);
		foreach (var slot in dates)
		{
			var window = ToWindow(input, slot, zone);
			var reservation = await booking.CreateReservationAsync(new CreateRoomReservationDto
			{
				RoomId = input.RoomId.Value, Date = window.Date, StartTime = window.StartTime, EndTime = window.EndTime,
				AcademicMediumId = window.AcademicMediumId, Purpose = "Scheduled school meeting or event",
				ReservationType = input.Kind == "Meeting" ? RoomReservationType.Meeting : RoomReservationType.Event
			});
			state.Reservations[slot.Key] = reservation.Id;
		}
	}

	internal async Task ReleaseAsync(SchoolScheduleState state, IEnumerable<string> keys)
	{
		foreach (var key in keys.ToArray())
		{
			if (!state.Reservations.Remove(key, out var id)) continue;
			await booking.CancelReservationAsync(id, "School schedule updated or cancelled.");
		}
	}

	private static RoomConflictWindow ToWindow(SchoolScheduleInput input, SchoolScheduleSlot slot, TimeZoneInfo zone, Guid? reservationId = null)
	{
		var start = TimeZoneInfo.ConvertTime(slot.Start, zone);
		var end = TimeZoneInfo.ConvertTime(slot.End, zone);
		if (input.AllDay || end.Date != start.Date)
			throw SchoolScheduleRecurrence.Invalid("Select a named venue for an all-day or overnight schedule, or choose a same-day timed room booking.");
		return new RoomConflictWindow(input.RoomId!.Value, start.Date, start.TimeOfDay, end.TimeOfDay,
			reservationId == Guid.Empty ? null : reservationId, null, null, null, input.AutoGroup?.MediumIds.Count == 1 ? input.AutoGroup.MediumIds[0] : null);
	}
}
