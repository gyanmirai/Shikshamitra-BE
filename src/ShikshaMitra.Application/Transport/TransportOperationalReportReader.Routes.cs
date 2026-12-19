using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public partial class TransportOperationalReportReader
{
	private async Task<TransportReportPreviewDto> ReadRoutesAsync(TransportReportRequestDto input, ReportPeriod period)
	{
		var demand = input.ReportType is "StopDistribution" or "ZoneDemand";
		var data = await LoadRoutesAsync(input, withFleet: !demand, withZones: demand, withStaff: input.ReportType is "RouteSheet" or "RouteReadiness");
		if (input.ReportType == "RouteRegister") return RouteRegister(input, data);
		if (input.ReportType == "RouteSheet") return RouteSheet(input, data);
		if (input.ReportType == "RouteReadiness") return RouteReadiness(input, data);
		var population = await LoadPopulationAsync(input, period.AsOf, period.AsOf, studentsOnly: demand, withLegacyLinks: input.ReportType == "RouteCapacity");
		var allocations = population.At(period.AsOf, data.Routes);
		if (input.ReportType == "RouteCapacity") return RouteCapacity(input, data, population, allocations);
		if (input.ReportType == "StopDistribution") return StopDistribution(input, data, allocations);
		return await ZoneDemandAsync(input, period, data, population, allocations);
	}

	private static TransportReportPreviewDto RouteRegister(TransportReportRequestDto input, RouteData data)
	{
		var published = data.Trips.Where(trip => IsPublished(trip, data)).ToLookup(trip => trip.RouteId);
		var rows = data.Routes.Values.Where(route => (!input.RouteId.HasValue || input.RouteId == route.Id) &&
			ServesDirection(ServiceDirection(route), input.Direction) && Matches(input.Status, RouteStatus(route)))
			.OrderBy(route => route.RouteCode).ThenBy(route => route.RouteName).ToArray();
		return Report(["Route code", "Route", "Direction", "Start point", "End point", "Configured stops", "Scheduled stops", "Vehicles", "Status"],
			rows.Select(route => new object?[] { route.RouteCode, route.RouteName, ServiceDirection(route), route.StartPoint,
				route.EndPoint, data.ConfiguredStops[route.Id].Select(stop => stop.StopId).Distinct().Count(),
				published[route.Id].SelectMany(trip => data.TripStops[trip.Id]).Select(stop => stop.StopId).Distinct().Count(),
				JoinNames(published[route.Id].Select(trip => VehicleName(data, trip.VehicleId))), RouteStatus(route) }),
			summary: new() { ["Routes"] = rows.Length, ["Published"] = rows.Count(route => RouteStatus(route) == "Published"),
				["Draft"] = rows.Count(route => RouteStatus(route) == "Draft") });
	}

	private static TransportReportPreviewDto RouteSheet(TransportReportRequestDto input, RouteData data)
	{
		var trips = data.Trips.Where(trip => IsPublished(trip, data) && MatchesTrip(input, trip))
			.OrderBy(trip => data.Routes[trip.RouteId].RouteName).ThenBy(trip => trip.Direction).ThenBy(trip => trip.StartTime).ToArray();
		var rows = trips.SelectMany(trip => data.TripStops[trip.Id].OrderBy(stop => stop.Order).Select(stop => new object?[]
		{
			data.Routes[trip.RouteId].RouteCode, data.Routes[trip.RouteId].RouteName, trip.Direction, trip.Name,
			string.Join(", ", trip.OperatingDays.Where(day => day is >= 0 and <= 6).Distinct().OrderBy(day => day == 0 ? 7 : day).Select(day => ((DayOfWeek)day).ToString())),
			trip.StartTime, trip.EndTime, stop.Order, StopName(data, stop.StopId), stop.ArrivalTime,
			VehicleName(data, trip.VehicleId), StaffName(data, trip.DriverStaffId), StaffName(data, trip.AttendantStaffId)
		}));
		var report = Report(["Route code", "Route", "Direction", "Schedule", "Operating days", "Start", "End", "Sequence", "Stop",
			"Expected arrival", "Vehicle", "Driver", "Conductor"], rows);
		report.EmployeeIds = NamedEmployees(data, trips);
		return report;
	}

	private static int? Capacity(TransportScheduledTrip trip, RouteData data)
	{
		var vehicleCapacity = trip.VehicleId.HasValue ? data.Vehicles.GetValueOrDefault(trip.VehicleId.Value)?.SeatingCapacity : null;
		return (trip.SeatCapacity, vehicleCapacity) switch
		{
			(> 0, > 0) => Math.Min(trip.SeatCapacity.Value, vehicleCapacity.Value),
			(> 0, _) => trip.SeatCapacity,
			(_, > 0) => vehicleCapacity,
			_ => null
		};
	}

	private static TransportReportPreviewDto RouteCapacity(TransportReportRequestDto input, RouteData data,
		AllocationPopulation population, RiderAllocation[] allocations)
	{
		var trips = data.Trips.Where(trip => IsPublished(trip, data) && MatchesTrip(input, trip)).ToArray();
		var evaluated = trips.Select(trip =>
		{
			var riders = allocations.Where(allocation => Covers(trip, allocation, data, population)).ToArray();
			var occupied = riders.Select(rider => rider.Member.Id).Distinct().Count();
			var capacity = Capacity(trip, data);
			var status = capacity == null ? "Unknown" : occupied > capacity ? "Over capacity" : occupied == capacity ? "Full" : "Available";
			return new { Trip = trip, Riders = riders, Capacity = capacity, Occupied = occupied, Status = status };
		}).Where(row => Matches(input.Status, row.Status)).OrderBy(row => data.Routes[row.Trip.RouteId].RouteName)
			.ThenBy(row => row.Trip.Direction).ToArray();
		return Report(["Assignment as of", "Route code", "Route", "Direction", "Schedule", "Vehicle", "Capacity", "Assigned students", "Occupied seats", "Available seats", "Occupancy (%)", "Status"],
			evaluated.Select(row => new object?[] { input.AsOf, data.Routes[row.Trip.RouteId].RouteCode, data.Routes[row.Trip.RouteId].RouteName,
				row.Trip.Direction, row.Trip.Name, VehicleName(data, row.Trip.VehicleId), row.Capacity,
				row.Riders.Count(rider => rider.Member.StudentId.HasValue), row.Occupied,
				row.Capacity.HasValue ? Math.Max(0, row.Capacity.Value - row.Occupied) : null,
				row.Capacity is > 0 ? Math.Round((decimal)row.Occupied * 100 / row.Capacity.Value, 2) : null, row.Status }),
			evaluated.SelectMany(row => row.Riders).Select(rider => rider.Member.StudentId).OfType<Guid>(),
			new() { ["Schedules"] = evaluated.Length, ["Over capacity"] = evaluated.Count(row => row.Status == "Over capacity"),
				["Full"] = evaluated.Count(row => row.Status == "Full"), ["Unknown capacity"] = evaluated.Count(row => row.Status == "Unknown") });
	}

	private static TransportReportPreviewDto RouteReadiness(TransportReportRequestDto input, RouteData data)
	{
		var rows = new List<(object?[] Row, bool Ready)>();
		var includedTrips = new List<TransportScheduledTrip>();
		foreach (var route in data.Routes.Values.Where(route => !input.RouteId.HasValue || input.RouteId == route.Id).OrderBy(route => route.RouteName))
		{
			var direction = ServiceDirection(route);
			var directions = direction == "Both" ? new[] { "Pickup", "Drop" } : direction is "Pickup" or "Drop" ? [direction] : Array.Empty<string>();
			if (directions.Length == 0) directions = data.Trips.Where(trip => trip.RouteId == route.Id && trip.Direction is "Pickup" or "Drop")
				.Select(trip => trip.Direction).Distinct().DefaultIfEmpty("Unknown").ToArray();
			foreach (var service in directions.Where(service => Matches(input.Direction, service)))
			{
				var trips = data.Trips.Where(trip => trip.RouteId == route.Id && trip.Direction == service).ToArray();
				var published = trips.Where(trip => IsPublished(trip, data)).ToArray();
				if (published.Length == 0) AddRow(null);
				else foreach (var trip in published) AddRow(trip);

				void AddRow(TransportScheduledTrip? trip)
				{
					var issues = new List<string>();
					if (route.Status != TransportRecordStatus.Active) issues.Add("Inactive route");
					if (route.IsPlanningDraft) issues.Add("Route draft");
					if (trip == null) issues.Add(trips.Any(candidate => candidate.NeedsReview) ? "Schedule needs review" : "Missing published schedule");
					else
					{
						if (trip.StartTime == null || trip.EndTime == null || trip.OperatingDays.Length == 0) issues.Add("Schedule incomplete");
						if (!data.TripStops[trip.Id].Any()) issues.Add("Missing scheduled stops");
						else if (data.TripStops[trip.Id].Any(stop => data.Stops.GetValueOrDefault(stop.StopId) is not { Status: TransportRecordStatus.Active })) issues.Add("Inactive or missing stop");
						if (!trip.VehicleId.HasValue || data.Vehicles.GetValueOrDefault(trip.VehicleId.Value) is not { Status: TransportVehicleStatus.Active }) issues.Add("Vehicle unavailable");
						if (!trip.DriverStaffId.HasValue || data.Staff.GetValueOrDefault(trip.DriverStaffId.Value) is not { Status: TransportStaffStatus.Active, Role: TransportStaffRole.Driver }) issues.Add("Driver unavailable");
						if (trip.AttendantStaffId.HasValue && data.Staff.GetValueOrDefault(trip.AttendantStaffId.Value) is not { Status: TransportStaffStatus.Active }) issues.Add("Conductor unavailable");
						if (Capacity(trip, data) == null) issues.Add("Capacity unavailable");
					}
					var ready = issues.Count == 0;
					var status = ready ? "Ready" : "Needs attention";
					if (Matches(input.Status, status))
					{
						rows.Add(([route.RouteCode, route.RouteName, service, trip?.Name,
							VehicleName(data, trip?.VehicleId), StaffName(data, trip?.DriverStaffId), status, JoinNames(issues)], ready));
						if (trip != null) includedTrips.Add(trip);
					}
				}
			}
		}
		var report = Report(["Route code", "Route", "Direction", "Schedule", "Vehicle", "Driver", "Status", "Issues"],
			rows.Select(row => row.Row), summary: new() { ["Ready"] = rows.Count(row => row.Ready), ["Needs attention"] = rows.Count(row => !row.Ready) });
		report.EmployeeIds = NamedEmployees(data, includedTrips);
		return report;
	}

	private static TransportReportPreviewDto StopDistribution(TransportReportRequestDto input, RouteData data, RiderAllocation[] allocations)
	{
		var scheduled = data.Trips.Where(trip => IsPublished(trip, data) && (!input.RouteId.HasValue || input.RouteId == trip.RouteId))
			.SelectMany(trip => data.TripStops[trip.Id].Select(stop => (stop.StopId, trip.RouteId))).ToLookup(link => link.StopId);
		var stopRows = data.Stops.Values.Where(stop => (!input.StopId.HasValue || input.StopId == stop.Id) && MatchesZone(input, data, stop) &&
			(!input.RouteId.HasValue || scheduled[stop.Id].Any())).OrderBy(stop => stop.StopName).Select(stop =>
		{
			var riders = allocations.Where(allocation => (!input.RouteId.HasValue || input.RouteId == allocation.Assignment.RouteId) &&
				(allocation.PickupStop == stop.Id || allocation.DropStop == stop.Id)).ToArray();
			return new { Stop = stop, Riders = riders, Routes = scheduled[stop.Id].Select(link => link.RouteId).Distinct().ToArray() };
		}).ToArray();
		return Report(["Stop", "Zone", "Routes", "Pickup students", "Drop students", "Unique students", "Status"],
			stopRows.Select(row => new object?[] { row.Stop.StopName, ZoneName(data, row.Stop),
				JoinNames(row.Routes.Select(route => data.Routes.GetValueOrDefault(route)?.RouteName)),
				row.Riders.Count(rider => rider.PickupStop == row.Stop.Id), row.Riders.Count(rider => rider.DropStop == row.Stop.Id),
				row.Riders.Select(rider => rider.Member.StudentId).Distinct().Count(), row.Stop.Status }),
			stopRows.SelectMany(row => row.Riders).Select(rider => rider.Member.StudentId).OfType<Guid>());
	}

	private async Task<TransportReportPreviewDto> ZoneDemandAsync(TransportReportRequestDto input, ReportPeriod period, RouteData data,
		AllocationPopulation population, RiderAllocation[] allocations)
	{
		var tenantId = CurrentTenant.Id;
		var studentIds = population.Students.Keys.ToArray();
		var snapshotEnd = SchoolDateStartUtc(period.AsOf.AddDays(1), period);
		var requests = await LoadAsync<TransportApplication>(application => application.TenantId == tenantId &&
			application.AcademicYearId == input.AcademicYearId && application.StudentId.HasValue &&
			Enumerable.Contains(studentIds, application.StudentId.Value) && application.CreationTime < snapshotEnd &&
			(application.Status == TransportApplicationStatus.Pending || application.Status == TransportApplicationStatus.Hold));
		var requestedZones = requests.SelectMany(request =>
		{
			var mapped = RequestStops(request).Where(data.Stops.ContainsKey).Select(stop => ZoneName(data, data.Stops[stop])).Distinct().ToArray();
			if (mapped.Length == 0) mapped = ["Unassigned zone"];
			return mapped.Select(zone => (Request: request, Zone: zone));
		}).ToLookup(item => item.Zone);
		var stopsByZone = data.Stops.Values.Where(stop => MatchesZone(input, data, stop)).ToLookup(stop => ZoneName(data, stop));
		var zones = data.Zones.Values.Where(zone => Matches(input.ZoneId, zone.Id.ToString()) || Matches(input.ZoneId, zone.Name))
			.Select(zone => zone.Name).Union(stopsByZone.Select(group => group.Key));
		if (string.IsNullOrEmpty(input.ZoneId)) zones = zones.Union(requestedZones.Select(group => group.Key));
		var zoneRows = zones.OrderBy(zone => zone).Select(zone =>
			{
				var stopIds = stopsByZone[zone].Select(stop => stop.Id).ToHashSet();
				var riders = allocations.Where(rider => rider.PickupStop.HasValue && stopIds.Contains(rider.PickupStop.Value) ||
					rider.DropStop.HasValue && stopIds.Contains(rider.DropStop.Value)).ToArray();
				var demand = requestedZones[zone].Select(item => item.Request).DistinctBy(request => request.Id).ToArray();
				var routes = data.Trips.Where(trip => IsPublished(trip, data) && data.TripStops[trip.Id].Any(stop => stopIds.Contains(stop.StopId)))
					.Select(trip => trip.RouteId).Distinct().Count();
				return new { Zone = zone, Stops = stopIds.Count, Riders = riders, Pending = demand, Routes = routes };
			}).ToArray();
		var ids = zoneRows.SelectMany(row => row.Riders.Select(rider => rider.Member.StudentId).Concat(row.Pending.Select(request => request.StudentId))).OfType<Guid>();
		return Report(["Zone", "Configured stops", "Published routes serving zone", "Allocated students", "Pending/hold requests (current)"],
			zoneRows.Select(row => new object?[] { row.Zone, row.Stops, row.Routes, row.Riders.Select(rider => rider.Member.StudentId).Distinct().Count(), row.Pending.Length }), ids);
	}
}
