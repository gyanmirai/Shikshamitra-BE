using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;

namespace ShikshaMitra.TenantSettings.AcademicSetups.Divisions;

public class DivisionRoomConflictFeedback(
	IDivisionRepository divisions,
	AcademicHierarchyQueryScope queryScope,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	public async Task<T> WithConflictDetailsAsync<T>(Func<Task<T>> write)
	{
		try
		{
			return await write();
		}
		catch (DivisionRoomBookingConflictException exception)
		{
			var messages = await GetMessagesAsync([exception.Booking]);
			var message = messages[exception.Booking.RoomId];
			throw new BusinessException(exception.Code, message).WithData("message", message);
		}
	}

	public async Task<Dictionary<Guid, string>> GetMessagesAsync(IReadOnlyCollection<DivisionRoomBooking> conflicts)
	{
		if (conflicts.Count == 0) return [];
		var ids = conflicts.Select(booking => booking.DivisionId).Distinct().ToArray();
		var visible = await queryScope.DivisionsAsync(await divisions.GetQueryableAsync());
		var visibleIds = (await queries.ToListAsync(visible.Where(division => ids.Contains(division.Id))
			.Select(division => division.Id))).ToHashSet();
		return conflicts.ToDictionary(booking => booking.RoomId, booking => FormatMessage(booking, visibleIds));
	}

	private static string FormatMessage(DivisionRoomBooking booking, HashSet<Guid> visibleIds)
	{
		if (!visibleIds.Contains(booking.DivisionId)) return "Room already booked for another division";
		return $"Room already booked for {booking.DivisionName} in {booking.ShiftName ?? "a class without a shift"}";
	}
}
