using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.Transport;

internal static class TransportDashboardAnalytics
{
	internal sealed record Allocation(Guid MemberId, Guid RouteId, Guid? StudentId, Guid? PickupStopId, Guid? DropStopId);
	internal sealed record RunCount(DateOnly Date, int Started, int Completed);
	internal sealed record MembershipInterval(Guid MemberId, TransportMemberType MemberType, Guid SourceId,
		Guid RouteId, Guid? PickupStopId, Guid? DropStopId, DateTime From, DateTime? To, Guid Id);

	internal static string? ResolveDriverName(Guid? driverStaffId,
		IReadOnlyDictionary<Guid, TransportStaff> staffById, IReadOnlyDictionary<Guid, Employee> employeeById)
	{
		if (driverStaffId is not { } id || !staffById.TryGetValue(id, out var profile) ||
			!employeeById.TryGetValue(profile.EmployeeId, out var employee))
			return null;
		return string.IsNullOrWhiteSpace(employee.EmployeeName) ? employee.EmployeeCode : employee.EmployeeName;
	}

	public static Allocation ToAllocation(TransportMember member, TransportMemberRouteAssignment assignment)
	{
		var legacy = !assignment.PickupStopId.HasValue && !assignment.DropStopId.HasValue;
		return new(member.Id, assignment.RouteId, member.StudentId,
			legacy ? assignment.StopId : assignment.PickupStopId,
			legacy ? assignment.StopId : assignment.DropStopId);
	}

	public static TransportDashboardCapacityDto[] BuildCapacity(TransportRoute[] routes,
		TransportScheduledTrip[] trips, Allocation[] allocations, bool hasFullMediumScope = true)
	{
		var byRoute = trips.ToLookup(trip => trip.RouteId);
		var allocationsByRoute = allocations.ToLookup(item => item.RouteId);
		return routes.Select(route =>
		{
			var directions = byRoute[route.Id].GroupBy(trip => trip.Direction).ToDictionary(group => group.Key,
				group => group.Any(trip => trip.SeatCapacity is not > 0) ? (int?)null : group.Sum(trip => trip.SeatCapacity!.Value));
			var riders = allocationsByRoute[route.Id];
			var pickup = riders.Where(item => item.PickupStopId.HasValue).Select(item => item.MemberId).Distinct().Count();
			var drop = riders.Where(item => item.DropStopId.HasValue).Select(item => item.MemberId).Distinct().Count();
			var pickupCapacity = directions.GetValueOrDefault("Pickup");
			var dropCapacity = directions.GetValueOrDefault("Drop");
			var serviceDirections = directions.Count > 0 ? directions.Keys.ToHashSet() : GetLegacyRouteDirections(route);
			var occupied = (directions.ContainsKey("Pickup") ? pickup : 0) + (directions.ContainsKey("Drop") ? drop : 0);
			var capacity = (pickupCapacity ?? 0) + (dropCapacity ?? 0);
			var usage = !hasFullMediumScope || directions.Count == 0 || directions.Values.Any(value => value is null)
				? null : Percent(occupied, capacity);
			return new TransportDashboardCapacityDto(route.Id, route.RouteName, occupied, capacity, usage,
				hasFullMediumScope ? Percent(pickup, pickupCapacity) : null, hasFullMediumScope ? Percent(drop, dropCapacity) : null,
				hasFullMediumScope && serviceDirections.Contains("Pickup") ? pickup : null,
				hasFullMediumScope && serviceDirections.Contains("Drop") ? drop : null);
		}).OrderByDescending(route => route.UsagePercent).ThenBy(route => route.RouteName).ToArray();
	}

	public static (TransportDashboardStopDemandDto[] Stops, TransportDashboardZoneDemandDto Zones) BuildDemand(
		Allocation[] allocations, TransportStop[] stops, TransportZoneArea[] zones,
		IReadOnlyDictionary<Guid, HashSet<string>> routeDirections)
	{
		var stopById = stops.ToDictionary(stop => stop.Id);
		var zoneById = zones.ToDictionary(zone => zone.Id);
		var visits = allocations.Where(item => item.StudentId.HasValue).SelectMany(item => new[]
		{
			(item.StudentId, StopId: item.PickupStopId, Direction: "Pickup", item.RouteId),
			(item.StudentId, StopId: item.DropStopId, Direction: "Drop", item.RouteId)
		}).Where(visit => visit.StopId.HasValue && stopById.ContainsKey(visit.StopId.Value) &&
			(!routeDirections.TryGetValue(visit.RouteId, out var directions) || directions.Contains(visit.Direction))).ToArray();
		var mostUsed = visits.GroupBy(visit => visit.StopId!.Value)
			.Select(group => new TransportDashboardStopDemandDto(group.Key, stopById[group.Key].StopName,
				group.Select(visit => visit.StudentId).Distinct().Count()))
			.OrderByDescending(stop => stop.StudentCount).ThenBy(stop => stop.StopName).Take(5).ToArray();

		TransportDashboardZoneCountDto[] CountZones(string? direction) => visits.Where(visit => direction == null || visit.Direction == direction)
			.Select(visit => (visit.StudentId, Zone: ResolveZone(stopById[visit.StopId!.Value], zoneById)))
			.GroupBy(visit => visit.Zone, StringComparer.OrdinalIgnoreCase)
			.Select(group => new TransportDashboardZoneCountDto(group.Key, group.Select(visit => visit.StudentId).Distinct().Count()))
			.OrderByDescending(zone => zone.StudentCount).ThenBy(zone => zone.ZoneName).ToArray();

		return (mostUsed, new(CountZones("Pickup"), CountZones("Drop"), CountZones(null)));
	}

	internal static HashSet<string> GetLegacyRouteDirections(TransportRoute route) =>
		(route.PlanningServiceDirection ?? route.RouteType).Trim().ToLowerInvariant() switch
		{
			"pickup" or "pickup only" => ["Pickup"],
			"drop" or "drop only" => ["Drop"],
			"both" => ["Pickup", "Drop"],
			_ => []
		};

	public static TransportDashboardAttendanceDto BuildAttendance(DateOnly today, DateOnly yearStart, DateOnly yearEnd,
		IReadOnlyCollection<RunCount> counts)
	{
		if (today < yearStart)
			return new([], [], []);
		var end = today > yearEnd ? yearEnd : today;
		TransportDashboardAttendancePointDto Bucket(DateOnly first, DateOnly last, string label)
		{
			var rows = counts.Where(row => row.Date >= first && row.Date <= last).ToArray();
			return new(label, rows.Sum(row => row.Started), rows.Sum(row => row.Completed));
		}

		var daily = Enumerable.Range(0, 7).Select(index => end.AddDays(index - 6)).Where(date => date >= yearStart)
			.Select(date => Bucket(date, date, date.ToString("dd MMM", CultureInfo.InvariantCulture))).ToArray();
		var weekly = Enumerable.Range(0, 4).Select(index => end.AddDays(index * 7 - 27))
			.Select(date => (First: date < yearStart ? yearStart : date, Last: date.AddDays(6)))
			.Where(period => period.First <= period.Last)
			.Select(period => Bucket(period.First, period.Last, $"{period.First:dd MMM} – {period.Last:dd MMM}")).ToArray();
		var monthly = new List<TransportDashboardAttendancePointDto>();
		for (var month = new DateOnly(yearStart.Year, yearStart.Month, 1); month <= end; month = month.AddMonths(1))
		{
			monthly.Add(Bucket(month, month.AddMonths(1).AddDays(-1), month.ToString("MMM yyyy", CultureInfo.InvariantCulture)));
		}
		return new(daily, weekly, monthly.ToArray());
	}

	internal static TransportDashboardAttendanceDto BuildAttendanceRange(DateOnly from, DateOnly to, DateOnly schoolToday,
		IReadOnlyCollection<RunCount> counts)
	{
		var end = to < schoolToday ? to : schoolToday;
		if (end < from) return new([], [], []);
		var byDay = counts.ToDictionary(row => row.Date);
		TransportDashboardAttendancePointDto Bucket(DateOnly first, DateOnly last, string label)
		{
			var rows = Days(first, last).Select(day => byDay.GetValueOrDefault(day)).OfType<RunCount>();
			var started = 0;
			var completed = 0;
			foreach (var row in rows)
			{
				started += row.Started;
				completed += row.Completed;
			}
			return new(label, started, completed);
		}
		var daily = Days(from, end).Select(day => Bucket(day, day, day.ToString("dd MMM", CultureInfo.InvariantCulture))).ToArray();
		var weekly = new List<TransportDashboardAttendancePointDto>();
		for (var first = from; first <= end; first = first.AddDays(7))
		{
			var last = first.AddDays(6) < end ? first.AddDays(6) : end;
			weekly.Add(Bucket(first, last, $"{first:dd MMM} – {last:dd MMM}"));
		}
		var monthly = new List<TransportDashboardAttendancePointDto>();
		for (var month = new DateOnly(from.Year, from.Month, 1); month <= end; month = month.AddMonths(1))
		{
			var first = month < from ? from : month;
			var last = month.AddMonths(1).AddDays(-1);
			monthly.Add(Bucket(first, last < end ? last : end, month.ToString("MMM yyyy", CultureInfo.InvariantCulture)));
		}
		return new(daily, weekly.ToArray(), monthly.ToArray());
	}

	internal static bool MatchesDirection(Allocation allocation, string direction) => direction switch
	{
		"Pickup" => allocation.PickupStopId.HasValue,
		"Drop" => allocation.DropStopId.HasValue,
		_ => true
	};

	internal static Allocation SelectDirection(Allocation allocation, string direction) => direction switch
	{
		"Pickup" => allocation with { DropStopId = null },
		"Drop" => allocation with { PickupStopId = null },
		_ => allocation
	};

	internal static TransportMemberRouteAssignment[] EffectiveAssignments(IEnumerable<TransportMemberRouteAssignment> rows, DateTime snapshot) =>
		rows.Where(row => row.EffectiveFrom <= snapshot && (row.EffectiveTo == null || row.EffectiveTo > snapshot))
			.OrderByDescending(row => row.EffectiveFrom).ThenBy(row => row.Id).DistinctBy(row => row.MemberId).ToArray();

	internal static TransportDashboardMembershipPointDto[] BuildMembershipGrowth(DateOnly from, DateOnly to, DateOnly schoolToday,
		IReadOnlyCollection<MembershipInterval> intervals, Guid? routeId, string direction)
	{
		var end = to < schoolToday ? to : schoolToday;
		if (end < from) return [];
		var days = end.DayNumber - from.DayNumber + 1;
		var step = days <= 14 ? 1 : Math.Max(7, (int)Math.Ceiling(days / 12.0));
		var points = new List<TransportDashboardMembershipPointDto>();
		for (var first = from; first <= end; first = first.AddDays(step))
		{
			var day = first.AddDays(step - 1) < end ? first.AddDays(step - 1) : end;
			var date = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			var count = intervals.Where(row => row.From <= date && (row.To == null || row.To > date))
				.OrderByDescending(row => row.From).ThenBy(row => row.Id).DistinctBy(row => row.MemberId)
				.Where(row => (!routeId.HasValue || row.RouteId == routeId) &&
					(direction == "Both" || (direction == "Pickup" ? row.PickupStopId : row.DropStopId).HasValue))
				.Select(row => (row.MemberType, row.SourceId)).Distinct().Count();
			points.Add(new(day.ToString("dd MMM", CultureInfo.InvariantCulture), count));
		}
		return points.ToArray();
	}

	private static IEnumerable<DateOnly> Days(DateOnly from, DateOnly to) =>
		Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(index => from.AddDays(index));

	private static string ResolveZone(TransportStop stop, IReadOnlyDictionary<Guid, TransportZoneArea> zones) =>
		Guid.TryParse(stop.ZoneId, out var id) ? zones.GetValueOrDefault(id)?.Name ?? "Unassigned zone" :
		string.IsNullOrWhiteSpace(stop.ZoneId) ? "Unassigned zone" : stop.ZoneId;

	private static decimal? Percent(int occupied, int? capacity) =>
		capacity is > 0 ? Math.Round((decimal)occupied * 100 / capacity.Value, 2) : null;
}
