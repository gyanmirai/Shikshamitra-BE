using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Transport;

public class TransportScheduleValidator(
	IRepository<TransportScheduledTrip, Guid> trips,
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportVehicle, Guid> vehicles,
	IRepository<TransportStaff, Guid> staff,
	IRepository<TransportLegacyTripLink, Guid> riderLinks,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	public static TimeOnly? ParseTime(string? value)
	{
		if (string.IsNullOrEmpty(value))
		{
			return null;
		}

		return TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
			? time : throw Invalid("InvalidTime");
	}

	public static List<ScheduleStop> ParseStops(
		IReadOnlyList<TransportScheduledTripStopDto> stops, IReadOnlySet<Guid> activeConfiguredStops)
	{
		var ordered = stops.OrderBy(stop => stop.Order).ToList();
		if (ordered.Any(stop => !activeConfiguredStops.Contains(stop.StopId))
			|| ordered.Select(stop => stop.StopId).Distinct().Count() != ordered.Count
			|| !ordered.Select(stop => stop.Order).SequenceEqual(Enumerable.Range(1, ordered.Count)))
		{
			throw new BusinessException(TransportErrorCodes.RouteStopInvalid);
		}

		return ordered.Select(stop => new ScheduleStop(stop.StopId, stop.Order,
			ParseTime(stop.ArrivalTime), ParseTime(stop.DepartureTime))).ToList();
	}

	public static void ValidateSchedule(
		SaveTransportScheduledTripDto input, TimeOnly? start, TimeOnly? end, IReadOnlyList<ScheduleStop> stops)
	{
		if (input.Direction is not ("Pickup" or "Drop") || input.OperatingDays.Any(day => day is < 0 or > 6)
			|| input.SeatCapacity is <= 0 || start.HasValue && end <= start)
		{
			throw Invalid("InvalidSchedule");
		}

		var previous = start;
		foreach (var stop in stops)
		{
			var firstTime = stop.Arrival ?? stop.Departure;
			var lastTime = stop.Departure ?? stop.Arrival;
			if (firstTime < previous || lastTime > end || stop.Departure < stop.Arrival)
			{
				throw Invalid("InvalidStopTimeOrder");
			}

			previous = lastTime ?? previous;
		}
	}

	public static bool IsReady(TransportScheduledTrip trip, IReadOnlyList<TransportScheduledTripStop> stops) =>
		!trip.NeedsReview && trip.OperatingDays.Length > 0 && trip.StartTime.HasValue && trip.EndTime > trip.StartTime
		&& trip.SeatCapacity > 0 && stops.Count > 0;

	public async Task ValidateResourcesAsync(TransportScheduledTrip trip)
	{
		if (trip.VehicleId is { } vehicleId)
		{
			var vehicle = await vehicles.FirstOrDefaultAsync(item => item.Id == vehicleId &&
				item.AcademicMediumId == trip.AcademicMediumId && item.Status == TransportVehicleStatus.Active);
			if (vehicle == null || vehicle.SeatingCapacity < trip.SeatCapacity)
			{
				throw new BusinessException(TransportErrorCodes.RouteAssignmentInvalid).WithData("VehicleId", vehicleId);
			}
		}

		await ValidateStaffAsync(trip.DriverStaffId, trip.AcademicMediumId, TransportStaffRole.Driver);
		await ValidateStaffAsync(trip.AttendantStaffId, trip.AcademicMediumId, TransportStaffRole.Conductor);
	}

	public async Task ValidatePublicationAsync(
		List<TransportScheduledTrip> requested, Dictionary<Guid, List<TransportScheduledTripStop>> stopsByTrip,
		IReadOnlySet<Guid> activeConfiguredStops, Guid academicMediumId)
	{
		var routeQuery = await routes.GetQueryableAsync();
		var tripQuery = await trips.GetQueryableAsync();
		var requestedIds = requested.Select(item => item.Id).ToArray();
		var vehicleIds = requested.Where(trip => trip.VehicleId.HasValue).Select(trip => trip.VehicleId!.Value).Distinct().ToArray();
		var staffIds = requested.SelectMany(trip => new[] { trip.DriverStaffId, trip.AttendantStaffId })
			.OfType<Guid>().Distinct().ToArray();
		var scheduled = await queries.ToListAsync(from trip in tripQuery
			join route in routeQuery on trip.RouteId equals route.Id
			where trip.AcademicMediumId == academicMediumId && route.AcademicMediumId == academicMediumId
				&& trip.PublishedAt != null && route.Status == TransportRecordStatus.Active
				&& !Enumerable.Contains(requestedIds, trip.Id)
				&& (trip.VehicleId.HasValue && Enumerable.Contains(vehicleIds, trip.VehicleId.Value)
					|| trip.DriverStaffId.HasValue && Enumerable.Contains(staffIds, trip.DriverStaffId.Value)
					|| trip.AttendantStaffId.HasValue && Enumerable.Contains(staffIds, trip.AttendantStaffId.Value))
			select trip);
		await ValidateResourcesAsync(requested, vehicleIds, staffIds, academicMediumId);
		foreach (var candidate in requested)
		{
			var tripStops = stopsByTrip.GetValueOrDefault(candidate.Id) ?? [];
			if (tripStops.Any(stop => !activeConfiguredStops.Contains(stop.StopId)))
			{
				throw new BusinessException(TransportErrorCodes.RouteStopInvalid);
			}

			if (scheduled.Any(other => Conflicts(candidate, other)))
			{
				throw new BusinessException(TransportErrorCodes.RouteAssignmentConflict).WithData("TripName", candidate.Name);
			}
			scheduled.Add(candidate);
		}
	}

	private async Task ValidateResourcesAsync(IReadOnlyList<TransportScheduledTrip> requested, Guid[] vehicleIds,
		Guid[] staffIds, Guid academicMediumId)
	{
		var activeVehicles = vehicleIds.Length == 0 ? [] : await vehicles.GetListAsync(item => item.AcademicMediumId == academicMediumId
			&& item.Status == TransportVehicleStatus.Active && Enumerable.Contains(vehicleIds, item.Id));
		var activeStaff = staffIds.Length == 0 ? [] : await staff.GetListAsync(item => item.AcademicMediumId == academicMediumId
			&& item.Status == TransportStaffStatus.Active && Enumerable.Contains(staffIds, item.Id));
		var capacities = activeVehicles.ToDictionary(vehicle => vehicle.Id, vehicle => vehicle.SeatingCapacity);
		var roles = activeStaff.ToDictionary(person => person.Id, person => person.Role);
		foreach (var trip in requested)
		{
			if (trip.VehicleId is { } vehicleId &&
				(!capacities.TryGetValue(vehicleId, out var capacity) || capacity < trip.SeatCapacity))
			{
				throw new BusinessException(TransportErrorCodes.RouteAssignmentInvalid).WithData("VehicleId", vehicleId);
			}
			if (trip.DriverStaffId is { } driverId && (!roles.TryGetValue(driverId, out var driverRole) || driverRole != TransportStaffRole.Driver)
				|| trip.AttendantStaffId is { } attendantId && (!roles.TryGetValue(attendantId, out var attendantRole) || attendantRole != TransportStaffRole.Conductor))
			{
				throw new BusinessException(TransportErrorCodes.RouteAssignmentInvalid).WithData("TripName", trip.Name);
			}
		}
	}

	public async Task ValidateLinkedRidersAsync(
		TransportScheduledTrip updated, string previousDirection, IReadOnlyList<TransportScheduledTripStop> stops,
		IReadOnlyList<TransportScheduledTripStop> previousStops)
	{
		var linked = await riderLinks.GetListAsync(item => item.ScheduledTripId == updated.Id
			&& item.AcademicMediumId == updated.AcademicMediumId);
		if (linked.Count == 0 && !updated.PublishedAt.HasValue)
			return;

		var legacyIds = linked.Select(link => link.AssignmentId).ToArray();
		var previousStopIds = previousStops.Select(stop => stop.StopId).ToArray();
		var pickup = previousDirection == "Pickup";
		var drop = previousDirection == "Drop";
		var today = DateTime.UtcNow.Date;
		var current = await assignments.GetListAsync(item =>
			(item.EffectiveTo == null || item.EffectiveTo > today) &&
			item.AcademicMediumId == updated.AcademicMediumId && item.RouteId == updated.RouteId &&
			(Enumerable.Contains(legacyIds, item.Id) ||
				updated.PublishedAt.HasValue &&
				(pickup && item.PickupStopId.HasValue && Enumerable.Contains(previousStopIds, item.PickupStopId.Value) ||
				 drop && item.DropStopId.HasValue && Enumerable.Contains(previousStopIds, item.DropStopId.Value))));
		var retainedStops = stops.Select(stop => stop.StopId).ToHashSet();
		var riderCount = current.Select(assignment => assignment.MemberId).Distinct().Count();
		if (riderCount > 0 && (previousDirection != updated.Direction ||
			current.Any(assignment => !retainedStops.Contains(
				(pickup ? assignment.PickupStopId : assignment.DropStopId) ?? assignment.StopId)) ||
			updated.SeatCapacity.HasValue && updated.SeatCapacity.Value < riderCount))
		{
			throw Invalid("ActiveRidersRequireReassignment");
		}
	}

	public async Task EnsureTripHasNoRiderLinksAsync(TransportScheduledTrip trip)
	{
		if (await riderLinks.AnyAsync(link => link.TenantId == trip.TenantId &&
			link.AcademicMediumId == trip.AcademicMediumId && link.ScheduledTripId == trip.Id))
		{
			throw Invalid("LinkedRidersRequireReassignment");
		}
	}

	public static BusinessException Invalid(string reason) =>
		new BusinessException(TransportErrorCodes.RouteScheduleInvalid).WithData("Reason", reason);

	private async Task ValidateStaffAsync(Guid? staffId, Guid academicMediumId, TransportStaffRole role)
	{
		if (staffId is { } id && !await staff.AnyAsync(item => item.Id == id && item.AcademicMediumId == academicMediumId
			&& item.Role == role && item.Status == TransportStaffStatus.Active))
		{
			throw new BusinessException(TransportErrorCodes.RouteAssignmentInvalid).WithData("StaffId", id).WithData("Role", role);
		}
	}

	private static bool Conflicts(TransportScheduledTrip trip, TransportScheduledTrip other)
	{
		var sharesResource = trip.VehicleId.HasValue && trip.VehicleId == other.VehicleId
			|| trip.DriverStaffId.HasValue && (trip.DriverStaffId == other.DriverStaffId || trip.DriverStaffId == other.AttendantStaffId)
			|| trip.AttendantStaffId.HasValue && (trip.AttendantStaffId == other.AttendantStaffId || trip.AttendantStaffId == other.DriverStaffId);
		return sharesResource && trip.StartTime < other.EndTime && other.StartTime < trip.EndTime
			&& trip.OperatingDays.Intersect(other.OperatingDays).Any();
	}

	public sealed record ScheduleStop(Guid StopId, int Order, TimeOnly? Arrival, TimeOnly? Departure);
}
