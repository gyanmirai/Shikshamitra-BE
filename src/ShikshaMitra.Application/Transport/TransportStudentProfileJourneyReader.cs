using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Transport;

public class TransportStudentProfileJourneyReader(
	IReadOnlyRepository<TransportScheduledTrip, Guid> trips, IReadOnlyRepository<TransportScheduledTripStop, Guid> tripStops,
	IReadOnlyRepository<TransportLegacyTripLink, Guid> legacyLinks, IReadOnlyRepository<TransportSeatAllocation, Guid> seats,
	IReadOnlyRepository<TransportVehicleSeatLayout, Guid> seatLayouts, IReadOnlyRepository<TransportVehicle, Guid> vehicles,
	IReadOnlyRepository<TransportStaff, Guid> staff, IRepository<Employee, Guid> employees,
	IReadOnlyRepository<TransportAttendanceRun, Guid> runs, IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal sealed record AttendanceRow(Guid RunId, DateOnly Date, Guid TripId, string Direction, TransportAttendanceRider Rider)
	{
		internal string Status => Rider.FlagReason != null ? "Flagged" : Rider.DroppedAt.HasValue ? "DroppedOff" :
			Rider.BoardedAt.HasValue ? "Boarded" : Rider.DidNotRideReason != null ? "DidNotRide" : "NotRecorded";
	}

	internal async Task<AttendanceRow[]> ReadAttendanceAsync(Guid tenantId, Guid yearId, Guid[] memberIds, Guid[] routeIds,
		DateOnly today, DateOnly yearStart, DateOnly yearEnd)
	{
		if (memberIds.Length == 0 || routeIds.Length == 0) return [];
		// Only the selected student's member IDs are returned. Restrict the JSON snapshot reads to relevant routes
		// and the latest 30 service dates (including the last 30 dates of a past academic year).
		var end = today < yearEnd ? today : yearEnd;
		var from = end.AddDays(-29) > yearStart ? end.AddDays(-29) : yearStart;
		if (end < from) return [];
		var tripQuery = (await trips.GetQueryableAsync()).Where(t => t.TenantId == tenantId && t.AcademicYearId == yearId &&
			Enumerable.Contains(routeIds, t.RouteId));
		var rows = await queries.ToListAsync((await runs.GetQueryableAsync()).Where(r => r.TenantId == tenantId &&
			r.AcademicYearId == yearId && r.ServiceDate >= from && r.ServiceDate <= end && tripQuery.Any(t => t.Id == r.ScheduledTripId))
			.OrderByDescending(r => r.ServiceDate).ThenBy(r => r.Direction).ThenBy(r => r.Id));
		return rows.SelectMany(r => r.GetRiders().Where(rider => memberIds.Contains(rider.MemberId))
			.Select(rider => new AttendanceRow(r.Id, r.ServiceDate, r.ScheduledTripId, r.Direction, rider))).ToArray();
	}

	internal async Task<TransportStudentProfileJourneyDto[]> ReadJourneysAsync(Guid tenantId, Guid yearId,
		TransportMemberRouteAssignment assignment, TransportStudentProfileAssignmentDto profile, TransportRoute route, DateOnly today,
		bool canViewAttendance, AttendanceRow[] attendance)
	{
		var plans = route.Status == TransportRecordStatus.Active && !route.IsPlanningDraft
			? await trips.GetListAsync(t => t.TenantId == tenantId && t.AcademicYearId == yearId && t.RouteId == route.Id &&
				t.PublishedAt.HasValue && !t.NeedsReview) : [];
		var tripIds = plans.Select(t => t.Id).ToArray();
		var stopLinks = (await tripStops.GetListAsync(s => s.TenantId == tenantId && Enumerable.Contains(tripIds, s.ScheduledTripId)))
			.ToLookup(s => s.ScheduledTripId);
		var reviewed = await legacyLinks.GetListAsync(l => l.TenantId == tenantId && l.AcademicYearId == yearId &&
			l.AssignmentId == assignment.Id && l.Reviewed);
		var serviceDate = profile.EffectiveFrom > today ? profile.EffectiveFrom : today;
		var date = serviceDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var allocations = await seats.GetListAsync(s => s.TenantId == tenantId && s.AcademicYearId == yearId &&
			s.AssignmentId == assignment.Id && s.EffectiveFrom <= date && (s.EffectiveTo == null || s.EffectiveTo > date));
		var layoutIds = allocations.Select(s => s.LayoutId).Distinct().ToArray();
		var layouts = (await seatLayouts.GetListAsync(l => l.TenantId == tenantId && l.AcademicYearId == yearId &&
			Enumerable.Contains(layoutIds, l.Id))).ToDictionary(l => l.Id);
		var vehicleIds = plans.Select(t => t.VehicleId).OfType<Guid>().ToArray();
		var registrations = (await vehicles.GetListAsync(v => v.TenantId == tenantId && v.AcademicYearId == yearId &&
			Enumerable.Contains(vehicleIds, v.Id))).ToDictionary(v => v.Id, v => v.RegistrationNo);
		var staffIds = plans.SelectMany(t => new[] { t.DriverStaffId, t.AttendantStaffId }).OfType<Guid>().Distinct().ToArray();
		var staffQuery = (await staff.GetQueryableAsync()).Where(s => s.TenantId == tenantId && s.AcademicYearId == yearId &&
			Enumerable.Contains(staffIds, s.Id));
		var crew = (await queries.ToListAsync(from s in staffQuery
			join e in (await employees.GetQueryableAsync()).Where(e => e.TenantId == tenantId) on s.EmployeeId equals e.Id
			select new { s.Id, e.FirstName, e.LastName, e.EmployeeCode })).ToDictionary(row => row.Id,
			row => string.IsNullOrWhiteSpace(row.FirstName + row.LastName) ? row.EmployeeCode :
				string.Join(" ", new[] { row.FirstName, row.LastName }.Where(name => !string.IsNullOrWhiteSpace(name))));
		var endpoints = route.GetPlanningEndpoints();
		var result = new List<TransportStudentProfileJourneyDto>(2);
		AddDirection("Pickup", profile.PickupStopId, profile.PickupStopName);
		AddDirection("Drop", profile.DropStopId, profile.DropStopName);
		return result.ToArray();

		void AddDirection(string direction, Guid? stopId, string? stopName)
		{
			if (!stopId.HasValue) return;
			var pickup = direction == "Pickup";
			var terminal = pickup ? endpoints?.PickupEnd : endpoints?.DropStart;
			var terminalName = terminal?.Label;
			var candidates = plans.Where(t => t.Direction == direction && stopLinks[t.Id].Any(s => s.StopId == stopId) &&
				(!reviewed.Any(l => l.Direction == direction) || reviewed.Any(l => l.Direction == direction && l.ScheduledTripId == t.Id))).ToArray();
			var allocated = allocations.Where(s => s.Direction == direction).ToArray();
			if (candidates.Length > 1 && allocated.Length == 1)
				candidates = candidates.Where(t => t.Id == allocated[0].ScheduledTripId).ToArray();
			var trip = candidates.Length == 1 ? candidates[0] : null;
			var timedStop = trip == null ? null : stopLinks[trip.Id].FirstOrDefault(s => s.StopId == stopId);
			var stopTime = timedStop?.ArrivalTime ?? timedStop?.DepartureTime;
			var terminalTime = pickup ? trip?.EndTime : trip?.StartTime;
			var allocation = trip == null ? null : allocated.FirstOrDefault(s => s.ScheduledTripId == trip.Id && s.VehicleId == trip.VehicleId);
			var label = allocation != null && layouts.TryGetValue(allocation.LayoutId, out var layout)
				? SeatLabel(layout.GetDefinition(), allocation.Row, allocation.Position) : null;
			var actual = trip == null || serviceDate != today ? null : attendance.FirstOrDefault(a =>
				a.Date == today && a.TripId == trip.Id && a.Rider.MemberId == assignment.MemberId);
			var operatesToday = trip != null && trip.OperatingDays.Contains((int)serviceDate.DayOfWeek);
			var status = actual?.Status ?? (trip == null ? "ScheduleUnavailable" : !operatesToday ? "NotOperating" : "Scheduled");
			var actualAt = actual?.Status switch
			{
				"DroppedOff" => actual.Rider.DroppedAt,
				"Boarded" => actual.Rider.BoardedAt,
				"Flagged" or "DidNotRide" => actual.Rider.LastMarkedAt,
				_ => null
			};
			result.Add(new(direction, serviceDate, trip?.Id, pickup ? stopName : terminalName, pickup ? terminalName : stopName,
				pickup ? stopTime : terminalTime, pickup ? terminalTime : stopTime,
				trip?.VehicleId is Guid vehicleId ? registrations.GetValueOrDefault(vehicleId) : null, label,
				trip?.DriverStaffId is Guid driver ? crew.GetValueOrDefault(driver) : null,
				trip?.AttendantStaffId is Guid attendant ? crew.GetValueOrDefault(attendant) : null,
				status, actualAt, canViewAttendance));
		}
	}

	internal static string SeatLabel(TransportSeatLayoutDefinition definition, int row, int position) =>
		definition.Numbering == "Numeric" ? ((row - 1) * (definition.LeftSeats + definition.RightSeats) + position).ToString()
			: $"{row}{Letters(position)}";

	private static string Letters(int position) => position <= 26 ? ((char)('A' + position - 1)).ToString() :
		Letters((position - 1) / 26) + (char)('A' + (position - 1) % 26);
}
