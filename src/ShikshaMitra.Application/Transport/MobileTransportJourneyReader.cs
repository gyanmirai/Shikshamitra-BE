using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

/// <summary>Loads only transport data connected to one authorized student's assignments.</summary>
public sealed class MobileTransportJourneyReader(
	IRepository<TransportMember, Guid> members,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportApplication, Guid> applications,
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportScheduledTrip, Guid> trips,
	IRepository<TransportScheduledTripStop, Guid> tripStops,
	IRepository<TransportStop, Guid> stops,
	IRepository<TransportVehicle, Guid> vehicles,
	IRepository<TransportStaff, Guid> staff,
	IRepository<Employee, Guid> employees,
	IRepository<TransportSeatAllocation, Guid> seats,
	IRepository<TransportLegacyTripLink, Guid> legacyLinks,
	IRepository<TransportAttendanceRun, Guid> runs,
	IDataFilter dataFilter,
	ICurrentTenant tenant) : ITransientDependency
{
	internal async Task<AssignmentState> GetOverviewAsync(MobilePlacement placement, DateOnly date)
	{
		var data = await LoadAsync(placement, date, date, includeAttendance: false);
		var timestamp = Timestamp(date);
		var active = data.Assignments.FirstOrDefault(row => Covers(row, timestamp));
		var future = data.Assignments.Where(row => row.EffectiveFrom > timestamp).OrderBy(row => row.EffectiveFrom).FirstOrDefault();
		var selected = active ?? future ?? data.Assignments.FirstOrDefault(row => row.EffectiveFrom <= timestamp);
		if (selected == null) return new("NotEnabled", null);
		var start = selected.EffectiveFrom > timestamp ? selected.EffectiveFrom : timestamp;
		var seatRows = await seats.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == placement.Year.Id &&
			row.AssignmentId == selected.Id && row.EffectiveFrom <= start && (row.EffectiveTo == null || row.EffectiveTo > start));
		var legs = GetAssignedLegs(data, selected, date, requireOperatingDay: false).ToList();
		var staffIds = legs.Select(row => row.Trip?.DriverStaffId).OfType<Guid>().Distinct().ToArray();
		var staffRows = await staff.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == placement.Year.Id &&
			row.Status == TransportStaffStatus.Active && row.Role == TransportStaffRole.Driver && Enumerable.Contains(staffIds, row.Id));
		var employeeIds = staffRows.Select(row => row.EmployeeId).Distinct().ToArray();
		var drivers = (await employees.GetListAsync(row => row.TenantId == tenant.Id && Enumerable.Contains(employeeIds, row.Id) &&
			(row.EmployeeStatusType == null || row.EmployeeStatusType == EmployeeStatusType.Active))).ToDictionary(row => row.Id);
		var driverByStaff = staffRows.Where(row => drivers.ContainsKey(row.EmployeeId)).ToDictionary(row => row.Id, row => drivers[row.EmployeeId]);
		var route = data.Routes.GetValueOrDefault(selected.RouteId);
		var (pickupStop, dropStop) = GetDirectionalStops(data, selected);
		MobileTransportAssignmentLegDto? MapLeg(string direction, Guid? stopId)
		{
			if (!stopId.HasValue) return null;
			var leg = legs.Where(row => row.Direction == direction)
				.OrderByDescending(row => seatRows.Any(seat => seat.ScheduledTripId == row.Trip?.Id && seat.VehicleId == row.Trip?.VehicleId))
				.FirstOrDefault();
			var trip = leg?.Trip;
			var vehicle = trip?.VehicleId is { } vehicleId ? data.Vehicles.GetValueOrDefault(vehicleId) : null;
			var driver = (active != null || future != null) && trip?.DriverStaffId is { } driverId
				? driverByStaff.GetValueOrDefault(driverId) : null;
			var seat = seatRows.FirstOrDefault(row => row.ScheduledTripId == trip?.Id && row.VehicleId == trip?.VehicleId);
			return new(trip?.Id, stopId.Value, data.Stops.GetValueOrDefault(stopId.Value)?.StopName,
				leg?.NeighborhoodTime, direction == "Pickup" ? trip?.EndTime : trip?.StartTime,
				vehicle?.RegistrationNo, driver?.EmployeeName, driver?.MobileNo,
				seat == null ? null : $"{seat.Row}-{seat.Position}");
		}
		var result = new MobileTransportAssignmentDto(selected.Id, selected.MemberId, selected.RouteId,
			route?.RouteName ?? string.Empty, route?.RouteCode ?? string.Empty,
			MobileTransportServiceDirections.FromStops(pickupStop, dropStop), selected.FeeAmountSnapshot,
			selected.GetProperty<string>("PricingFeePeriod"), DateOnly.FromDateTime(selected.EffectiveFrom),
			selected.EffectiveTo.HasValue ? DateOnly.FromDateTime(selected.EffectiveTo.Value) : null,
			MapLeg("Pickup", pickupStop), MapLeg("Drop", dropStop));
		return new(active != null ? "Active" : future != null ? "ApprovedFuture" : "Ended", result);
	}

	internal async Task<MobileTransportJourneyDto> GetDayAsync(MobilePlacement placement, DateOnly date, DateOnly schoolDate)
	{
		var data = await LoadAsync(placement, date, date, includeAttendance: true);
		return BuildDay(data, date, schoolDate);
	}

	internal async Task<MobileTransportCalendarDto> GetMonthAsync(MobilePlacement placement, DateOnly first, DateOnly schoolDate)
	{
		var last = first.AddMonths(1).AddDays(-1);
		var data = await LoadAsync(placement, first, last, includeAttendance: true);
		var days = Enumerable.Range(0, last.Day).Select(offset =>
		{
			var day = BuildDay(data, first.AddDays(offset), schoolDate);
			return new MobileTransportCalendarDayDto(day.Date, CalendarStatus(day.Legs, "Pickup"), CalendarStatus(day.Legs, "Drop"));
		}).ToList();
		return new(first.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), days);
	}

	private static MobileTransportJourneyDto BuildDay(ScopedData data, DateOnly date, DateOnly schoolDate)
	{
		var timestamp = Timestamp(date);
		var applicable = data.Assignments.Where(row => Covers(row, timestamp)).ToList();
		var recorded = data.Runs.Where(row => row.ServiceDate == date).ToList();
		var legs = new List<MobileTransportJourneyLegDto>();
		foreach (var run in recorded)
		{
			// The persisted run snapshot contains the historical crew/stop/times. Never return its roster or event actors.
			var rider = run.GetRiders().FirstOrDefault(row => data.MemberIds.Contains(row.MemberId));
			if (rider == null) continue;
			var routeStops = run.GetStops();
			var boarding = routeStops.FirstOrDefault(row => row.Id == rider.BoardingStopId);
			var drop = routeStops.FirstOrDefault(row => row.Id == rider.DropStopId);
			legs.Add(new(run.Direction, run.RouteName, run.TripName, run.Vehicle, boarding?.Name, drop?.Name,
				boarding?.Time, drop?.Time, rider.BoardedAt, rider.DroppedAt, RiderStatus(rider), null, null));
		}
		foreach (var planned in applicable.SelectMany(row => GetAssignedLegs(data, row, date, requireOperatingDay: true))
			.Where(row => row.Trip != null && !recorded.Any(run => run.ScheduledTripId == row.Trip.Id)))
		{
			var trip = planned.Trip!;
			var pickup = planned.Direction == "Pickup";
			var route = data.Routes.GetValueOrDefault(trip.RouteId);
			var terminal = pickup ? route?.GetPlanningEndpoints()?.PickupEnd : route?.GetPlanningEndpoints()?.DropStart;
			var neighborhood = data.Stops.GetValueOrDefault(planned.StopId)?.StopName;
			var vehicle = trip.VehicleId is { } vehicleId ? data.Vehicles.GetValueOrDefault(vehicleId)?.RegistrationNo : null;
			// A changed schedule without a persisted run cannot establish the precise historical timetable.
			var historicalChanged = date < schoolDate && trip.LastModificationTime.HasValue && DateOnly.FromDateTime(trip.LastModificationTime.Value) > date;
			var terminalTime = historicalChanged ? null : pickup ? trip.EndTime : trip.StartTime;
			var neighborhoodTime = historicalChanged ? null : planned.NeighborhoodTime;
			legs.Add(new(trip.Direction, route?.RouteName ?? string.Empty, trip.Name, vehicle,
				pickup ? neighborhood : terminal?.Label ?? "School bus gate", pickup ? terminal?.Label ?? "School bus gate" : neighborhood,
				pickup ? neighborhoodTime : terminalTime, pickup ? terminalTime : neighborhoodTime, null, null,
				date < schoolDate ? "NotMarked" : "Scheduled", null, null));
		}
		return new(date, legs.Count == 0 ? "NoService" : "Active", legs.OrderBy(leg => leg.Direction == "Pickup" ? 0 : 1)
			.ThenBy(leg => leg.PlannedBoardingTime).ToList());
	}

	internal static string RiderStatus(TransportAttendanceRider rider) => rider.FlagReason != null ? "Flagged" :
		rider.DidNotRideReason != null ? "DidNotRide" : rider.DroppedAt.HasValue ? "DroppedOff" :
		rider.BoardedAt.HasValue ? "OnBoard" : "NotMarked";

	private static string CalendarStatus(IReadOnlyList<MobileTransportJourneyLegDto> legs, string direction)
	{
		var states = legs.Where(row => row.Direction == direction).Select(row => row.Status).ToHashSet();
		return new[] { "Flagged", "DidNotRide", "OnBoard", "NotMarked", "Scheduled", "DroppedOff" }.FirstOrDefault(states.Contains) ?? "NoService";
	}

	private static IEnumerable<PlannedLeg> GetAssignedLegs(ScopedData data, TransportMemberRouteAssignment assignment,
		DateOnly date, bool requireOperatingDay)
	{
		var (pickup, drop) = GetDirectionalStops(data, assignment);
		foreach (var (direction, stopId) in new[] { ("Pickup", pickup), ("Drop", drop) })
		{
			if (!stopId.HasValue) continue;
			var route = data.Routes.GetValueOrDefault(assignment.RouteId);
			if (route == null || route.IsPlanningDraft || route.Status != TransportRecordStatus.Active) continue;
			var reviewed = data.LegacyLinks.Where(row => row.AssignmentId == assignment.Id && row.Direction == direction && row.Reviewed)
				.Select(row => row.ScheduledTripId).ToHashSet();
			var match = data.Trips.Where(trip => trip.RouteId == assignment.RouteId && trip.Direction == direction &&
				(!requireOperatingDay || trip.OperatingDays.Contains((int)date.DayOfWeek) && DateOnly.FromDateTime(trip.PublishedAt!.Value) <= date) &&
				(reviewed.Count == 0 || reviewed.Contains(trip.Id)))
				.Select(trip => new { Trip = trip, Stop = data.TripStops[trip.Id].FirstOrDefault(row => row.StopId == stopId.Value) })
				.Where(row => row.Stop != null && data.Stops.GetValueOrDefault(stopId.Value)?.Status == TransportRecordStatus.Active)
				.OrderByDescending(row => row.Trip.OperatingDays.Contains((int)date.DayOfWeek))
				.ThenBy(row => row.Trip.StartTime).ThenBy(row => row.Trip.Id);
			foreach (var row in match)
				yield return new(direction, stopId.Value, row.Trip, row.Stop!.ArrivalTime ?? row.Stop.DepartureTime);
		}
	}

	private static (Guid? Pickup, Guid? Drop) GetDirectionalStops(ScopedData data, TransportMemberRouteAssignment assignment)
	{
		if (assignment.PickupStopId.HasValue || assignment.DropStopId.HasValue)
			return (assignment.PickupStopId, assignment.DropStopId);
		var application = assignment.ApplicationId.HasValue ? data.Applications.GetValueOrDefault(assignment.ApplicationId.Value) : null;
		var route = data.Routes.GetValueOrDefault(assignment.RouteId);
		var service = MobileTransportServiceDirections.Normalize(application?.PickupType ?? route?.PlanningServiceDirection ?? route?.RouteType);
		return (service is "Pickup" or "Both" ? assignment.StopId : null, service is "Drop" or "Both" ? assignment.StopId : null);
	}

	private async Task<ScopedData> LoadAsync(MobilePlacement placement, DateOnly first, DateOnly last, bool includeAttendance)
	{
		var yearId = placement.Year.Id;
		var memberIds = (await members.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == yearId &&
			row.MemberType == TransportMemberType.Student && row.StudentId == placement.Student.Id)).Select(row => row.Id).ToArray();
		if (memberIds.Length == 0)
			return new([], [], [], [], [], Array.Empty<TransportScheduledTripStop>().ToLookup(row => row.ScheduledTripId), [], [], [], []);
		var assignmentRows = (await assignments.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == yearId &&
			Enumerable.Contains(memberIds, row.MemberId))).OrderByDescending(row => row.EffectiveFrom).ThenByDescending(row => row.CreationTime).ToList();
		var assignmentIds = assignmentRows.Select(row => row.Id).ToArray();
		var routeIds = assignmentRows.Select(row => row.RouteId).Distinct().ToArray();
		var appIds = assignmentRows.Select(row => row.ApplicationId).OfType<Guid>().Distinct().ToArray();
		var routeRows = (await routes.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == yearId &&
			Enumerable.Contains(routeIds, row.Id))).ToDictionary(row => row.Id);
		var appRows = (await applications.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == yearId &&
			row.StudentId == placement.Student.Id && Enumerable.Contains(appIds, row.Id))).ToDictionary(row => row.Id);
		var tripRows = await trips.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == yearId &&
			row.PublishedAt.HasValue && !row.NeedsReview && Enumerable.Contains(routeIds, row.RouteId));
		var tripIds = tripRows.Select(row => row.Id).ToArray();
		var vehicleIds = tripRows.Select(row => row.VehicleId).OfType<Guid>().Distinct().ToArray();
		var stopRows = await tripStops.GetListAsync(row => row.TenantId == tenant.Id && Enumerable.Contains(tripIds, row.ScheduledTripId));
		var stopIds = stopRows.Select(row => row.StopId).Concat(assignmentRows.SelectMany(row =>
			new Guid?[] { row.StopId, row.PickupStopId, row.DropStopId }.OfType<Guid>())).Distinct().ToArray();
		var stopDetails = (await stops.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == yearId &&
			Enumerable.Contains(stopIds, row.Id))).ToDictionary(row => row.Id);
		var vehicleRows = (await vehicles.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == yearId &&
			Enumerable.Contains(vehicleIds, row.Id))).ToDictionary(row => row.Id);
		var linkRows = await legacyLinks.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == yearId &&
			Enumerable.Contains(assignmentIds, row.AssignmentId));
		var runRows = new List<TransportAttendanceRun>();
		if (includeAttendance && routeIds.Length != 0)
		{
			// Historical runs reference the route's original scheduled trips. Resolve even archived trip IDs,
			// then filter the private snapshots by exact student membership before constructing any response.
			Guid[] historicalTripIds;
			using (dataFilter.Disable<ISoftDelete>())
				historicalTripIds = (await trips.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == yearId &&
					Enumerable.Contains(routeIds, row.RouteId))).Select(row => row.Id).ToArray();
			runRows = (await runs.GetListAsync(row => row.TenantId == tenant.Id && row.AcademicYearId == yearId &&
				row.ServiceDate >= first && row.ServiceDate <= last && Enumerable.Contains(historicalTripIds, row.ScheduledTripId)))
				.Where(run => run.GetRiders().Any(rider => memberIds.Contains(rider.MemberId))).ToList();
		}
		return new(memberIds.ToHashSet(), assignmentRows, appRows, routeRows, tripRows, stopRows.ToLookup(row => row.ScheduledTripId),
			stopDetails, vehicleRows, linkRows, runRows.DistinctBy(row => row.Id).ToList());
	}

	private static DateTime Timestamp(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
	private static bool Covers(TransportMemberRouteAssignment assignment, DateTime date) =>
		assignment.EffectiveFrom <= date && (!assignment.EffectiveTo.HasValue || assignment.EffectiveTo > date);
	internal sealed record AssignmentState(string Status, MobileTransportAssignmentDto? Assignment);
	private sealed record PlannedLeg(string Direction, Guid StopId, TransportScheduledTrip? Trip, TimeOnly? NeighborhoodTime);
	private sealed record ScopedData(HashSet<Guid> MemberIds, List<TransportMemberRouteAssignment> Assignments,
		Dictionary<Guid, TransportApplication> Applications, Dictionary<Guid, TransportRoute> Routes,
		List<TransportScheduledTrip> Trips, ILookup<Guid, TransportScheduledTripStop> TripStops,
		Dictionary<Guid, TransportStop> Stops, Dictionary<Guid, TransportVehicle> Vehicles,
		List<TransportLegacyTripLink> LegacyLinks, List<TransportAttendanceRun> Runs);
}
