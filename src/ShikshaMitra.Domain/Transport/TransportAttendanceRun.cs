using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportAttendanceRun : AuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicMediumId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid ScheduledTripId { get; private set; }
	public Guid? DriverUserId { get; private set; }
	public Guid? ConductorUserId { get; private set; }
	public DateOnly ServiceDate { get; private set; }
	public string RouteName { get; private set; } = string.Empty;
	public string TripName { get; private set; } = string.Empty;
	public string Direction { get; private set; } = string.Empty;
	public string? Vehicle { get; private set; }
	public TimeOnly? StartTime { get; private set; }
	public TimeOnly? EndTime { get; private set; }
	public DateTimeOffset? ClosedAt { get; private set; }
	public string StopsJson { get; private set; } = "[]";
	public string RidersJson { get; private set; } = "[]";
	public string EventsJson { get; private set; } = "[]";

	private TransportAttendanceRun() { }

	public TransportAttendanceRun(Guid id, Guid tenantId, Guid academicYearId, TransportScheduledTrip trip,
		DateOnly date, string routeName, string? vehicle, IReadOnlyList<TransportAttendanceStop> stops,
		IReadOnlyList<TransportAttendanceRider> riders, Guid userId, DateTimeOffset now) : base(id)
	{
		TenantId = tenantId;
		AcademicMediumId = trip.AcademicMediumId;
		AcademicYearId = academicYearId;
		ScheduledTripId = trip.Id;
		ServiceDate = date;
		RouteName = routeName;
		TripName = trip.Name;
		Direction = trip.Direction;
		Vehicle = vehicle;
		StartTime = trip.StartTime;
		EndTime = trip.EndTime;
		StopsJson = JsonSerializer.Serialize(stops);
		RidersJson = JsonSerializer.Serialize(riders);
		Append(new(userId, now, "Start"));
	}

	public TransportAttendanceStop[] GetStops() => JsonSerializer.Deserialize<TransportAttendanceStop[]>(StopsJson)!;
	public void SetCrew(Guid? driverUserId, Guid? conductorUserId)
	{
		DriverUserId = driverUserId;
		ConductorUserId = conductorUserId;
	}
	public TransportAttendanceRider[] GetRiders() => JsonSerializer.Deserialize<TransportAttendanceRider[]>(RidersJson)!;
	public TransportAttendanceEvent[] GetEvents() => JsonSerializer.Deserialize<TransportAttendanceEvent[]>(EventsJson)!;

	public void Mark(Guid memberId, Guid stopId, string action, string? reason, Guid userId, DateTimeOffset now)
	{
		EnsureOpen();
		var riders = GetRiders();
		var index = Array.FindIndex(riders, rider => rider.MemberId == memberId);
		if (index < 0)
			throw Invalid("RiderNotExpected");

		var rider = riders[index];
		if (stopId != rider.BoardingStopId && stopId != rider.DropStopId)
			throw Invalid("InvalidStop");

		reason = reason?.Trim();
		if (reason?.Length > 200)
			throw Invalid("InvalidReason");

		var hasReason = !string.IsNullOrEmpty(reason);
		riders[index] = (action switch
		{
			TransportAttendanceActions.Board when stopId == rider.BoardingStopId && rider.BoardedAt == null && rider.DidNotRideReason == null
				=> rider with { BoardedAt = now },
			TransportAttendanceActions.DropOff when stopId == rider.DropStopId && rider.BoardedAt != null && rider.DroppedAt == null
				=> rider with { DroppedAt = now },
			TransportAttendanceActions.UndoBoarding when stopId == rider.BoardingStopId && rider.BoardedAt != null && rider.DroppedAt == null && hasReason
				=> rider with { BoardedAt = null },
			TransportAttendanceActions.UndoDropOff when stopId == rider.DropStopId && rider.DroppedAt != null && hasReason
				=> rider with { DroppedAt = null },
			TransportAttendanceActions.DidNotRide when stopId == rider.BoardingStopId && rider.BoardedAt == null && rider.DidNotRideReason == null && hasReason
				=> rider with { DidNotRideReason = reason },
			TransportAttendanceActions.UndoDidNotRide when stopId == rider.BoardingStopId && rider.DidNotRideReason != null && hasReason
				=> rider with { DidNotRideReason = null },
			TransportAttendanceActions.Flag when hasReason => rider with { FlagReason = reason },
			TransportAttendanceActions.ClearFlag when rider.FlagReason != null && hasReason => rider with { FlagReason = null },
			_ => throw Invalid("InvalidTransition")
		}) with { LastMarkedAt = now };
		RidersJson = JsonSerializer.Serialize(riders);
		Append(new(userId, now, action, memberId, stopId, reason));
	}

	public void Close(bool busChecked, Guid userId, DateTimeOffset now)
	{
		EnsureOpen();
		if (!busChecked || GetRiders().Any(rider => rider.FlagReason != null ||
			(rider.BoardedAt == null ? rider.DidNotRideReason == null : rider.DroppedAt == null)))
			throw new BusinessException(TransportErrorCodes.AttendanceIncomplete);

		ClosedAt = now;
		Append(new(userId, now, "Close"));
	}

	private void Append(TransportAttendanceEvent item)
	{
		var events = JsonSerializer.Deserialize<List<TransportAttendanceEvent>>(EventsJson)!;
		events.Add(item);
		EventsJson = JsonSerializer.Serialize(events);
	}

	private void EnsureOpen()
	{
		if (ClosedAt.HasValue)
			throw Invalid("TripClosed");
	}

	private static BusinessException Invalid(string reason) =>
		new BusinessException(TransportErrorCodes.AttendanceInvalid).WithData("Reason", reason);
}
