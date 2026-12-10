using System;
using Volo.Abp;

namespace ShikshaMitra.TenantSettings.AcademicSetups.Divisions;

public sealed class DivisionRoomBooking
{
	public Guid DivisionId { get; init; }
	public string DivisionName { get; init; } = null!;
	public Guid StandardId { get; init; }
	public Guid AcademicYearId { get; init; }
	public Guid RoomId { get; init; }
	public Guid? ShiftId { get; init; }
	public string? ShiftName { get; init; }
	public TimeOnly? StartTime { get; init; }
	public TimeOnly? EndTime { get; init; }
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Roslynator", "RCS1194:Implement exception constructors",
	Justification = "Conflict feedback requires the booking that triggered the exception.")]
public sealed class DivisionRoomBookingConflictException : BusinessException
{
	public DivisionRoomBookingConflictException(DivisionRoomBooking booking)
		: base(TenantSettingsDomainErrorCodes.DivisionRoomAlreadyAssigned)
	{
		Booking = booking;
		WithData("message", "Room already booked for another division");
	}

	public DivisionRoomBooking Booking { get; }
}
