using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.TenantSettings.AcademicSetups.Divisions;

public class DivisionRoomBookingManager(
	IDivisionRepository divisions,
	IStandardRepository standards,
	IRepository<ShiftManagement, Guid> shifts) : DomainService
{
	public async Task<IQueryable<DivisionRoomBooking>?> FindRoomConflictsAsync(
		Guid standardId, Guid? excludedDivisionId = null, IQueryable<Standard>? scopedStandards = null)
	{
		var tenant = CurrentTenant.Id;
		var standardQuery = scopedStandards ?? await standards.GetQueryableAsync();
		var schedule = await AsyncExecuter.FirstOrDefaultAsync(standardQuery
			.Where(standard => standard.Id == standardId && standard.TenantId == tenant
				&& standard.Shift != null && standard.Shift.TenantId == tenant
				&& standard.Shift.StartTime < standard.Shift.EndTime)
			.Select(standard => new
			{
				YearId = standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId,
				standard.Shift!.StartTime,
				standard.Shift.EndTime
			}));
		if (schedule == null) return null;

		var bookings = (await divisions.GetRoomBookingsAsync()).Where(booking =>
			booking.AcademicYearId == schedule.YearId
			&& (booking.DivisionId != excludedDivisionId || booking.StandardId != standardId));
		return WithOverlappingTimes(bookings, schedule.StartTime, schedule.EndTime);
	}

	public async Task EnsureRoomAvailableAsync(Guid standardId, Guid roomId, Guid? excludedDivisionId)
	{
		var conflicts = await FindRoomConflictsAsync(standardId, excludedDivisionId) ?? throw ShiftRequired();
		await EnsureNoConflictAsync(conflicts.Where(booking => booking.RoomId == roomId));
	}

	public async Task ValidateClassShiftChangeAsync(Guid standardId, Guid? shiftId)
	{
		var bookings = await divisions.GetRoomBookingsAsync();
		var affected = bookings.Where(booking => booking.StandardId == standardId);
		if (!await AsyncExecuter.AnyAsync(affected)) return;

		var tenant = CurrentTenant.Id;
		var shift = await shifts.FindAsync(x => x.Id == shiftId && x.TenantId == tenant);
		if (shift == null || shift.StartTime >= shift.EndTime) throw ShiftRequired();

		var overlapping = WithOverlappingTimes(bookings, shift.StartTime, shift.EndTime, standardId: standardId);
		await EnsureNoConflictAsync(FindSharedRooms(affected, overlapping));
	}

	public async Task ValidateShiftTimeChangeAsync(Guid shiftId, TimeOnly start, TimeOnly end)
	{
		var bookings = await divisions.GetRoomBookingsAsync();
		await EnsureNoConflictAsync(FindSharedRooms(
			bookings.Where(booking => booking.ShiftId == shiftId),
			WithOverlappingTimes(bookings, start, end, shiftId: shiftId)));
	}

	private static IQueryable<DivisionRoomBooking> WithOverlappingTimes(
		IQueryable<DivisionRoomBooking> bookings, TimeOnly start, TimeOnly end,
		Guid? shiftId = null, Guid? standardId = null) =>
		bookings.Where(booking =>
			(shiftId.HasValue && booking.ShiftId == shiftId)
			|| (standardId.HasValue && booking.StandardId == standardId)
			|| booking.StartTime == null || booking.EndTime == null || booking.StartTime >= booking.EndTime
			|| (booking.StartTime < end && start < booking.EndTime));

	private static IQueryable<DivisionRoomBooking> FindSharedRooms(
		IQueryable<DivisionRoomBooking> affected, IQueryable<DivisionRoomBooking> overlapping) =>
		from booking in affected
		join other in overlapping on new { booking.AcademicYearId, booking.RoomId }
			equals new { other.AcademicYearId, other.RoomId }
		where booking.DivisionId != other.DivisionId
		select other;

	private async Task EnsureNoConflictAsync(IQueryable<DivisionRoomBooking> conflicts)
	{
		var conflict = await AsyncExecuter.FirstOrDefaultAsync(conflicts
			.OrderBy(booking => booking.DivisionName).ThenBy(booking => booking.DivisionId));
		if (conflict != null) throw new DivisionRoomBookingConflictException(conflict);
	}

	private static BusinessException ShiftRequired() => new(TenantSettingsDomainErrorCodes.DivisionRoomShiftRequired,
		"Select a shift for the class before assigning rooms to its divisions.");
}
