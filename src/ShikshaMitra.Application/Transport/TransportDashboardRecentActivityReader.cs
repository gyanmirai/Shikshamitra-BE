using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Transport;

public class TransportDashboardRecentActivityReader(
	IRepository<TransportApplication, Guid> applications,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportSeatAllocation, Guid> seats,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	private const int PreviewSize = 8;

	internal async Task<TransportDashboardActivityDto[]> ReadAsync(Guid tenantId, Guid yearId, DateOnly date,
		Guid? routeId, string direction, Guid[] allowedStudents, Guid[] allowedEmployees, bool allYearStudents,
		IReadOnlyDictionary<Guid, TransportMember> memberById, IReadOnlyCollection<TransportVehicle> vehicles,
		IReadOnlyCollection<TransportAttendanceRun> dayRuns, IReadOnlyDictionary<Guid, TransportScheduledTrip> knownTrips,
		bool canViewRequests, bool canViewVehicles, TimeZoneInfo zone)
	{
		var start = TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone);
		var end = TimeZoneInfo.ConvertTimeToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
		var result = new List<TransportDashboardActivityDto>();
		if (canViewRequests)
		{
			var requestQuery = await applications.GetQueryableAsync();
			var approvals = await queries.ToListAsync(requestQuery.Where(row => row.TenantId == tenantId && row.AcademicYearId == yearId &&
				row.Status == TransportApplicationStatus.Approved && row.ReviewedAt >= start && row.ReviewedAt < end &&
				(!routeId.HasValue || row.AssignedRouteId == routeId) &&
				(direction == "Both" || direction == "Pickup" && row.AssignedPickupStopId.HasValue ||
				 direction == "Drop" && row.AssignedDropStopId.HasValue ||
				 row.AssignedPickupStopId == null && row.AssignedDropStopId == null && row.AssignedStopId.HasValue) &&
				(row.StudentId.HasValue && (allYearStudents || Enumerable.Contains(allowedStudents, row.StudentId.Value)) ||
				 row.EmployeeId.HasValue && Enumerable.Contains(allowedEmployees, row.EmployeeId.Value)))
				.OrderByDescending(row => row.ReviewedAt).ThenBy(row => row.Id).Take(PreviewSize)
				.Select(row => new { row.Id, row.ApplicationType, row.ApplicantName, row.ReviewedAt, row.AssignedRouteId }));
			result.AddRange(approvals.Select(row => new TransportDashboardActivityDto($"request:{row.Id}",
				row.ApplicationType == TransportApplicationType.RouteTransfer ? "Route transfer" : "Request approved",
				row.ApplicantName, Utc(row.ReviewedAt!.Value), new("request", row.Id, row.AssignedRouteId))));

			var memberIds = memberById.Keys.ToArray();
			var assignmentQuery = await assignments.GetQueryableAsync();
			var seatQuery = await seats.GetQueryableAsync();
			var recentSeats = await queries.ToListAsync((from seat in seatQuery
				join assignment in assignmentQuery on seat.AssignmentId equals assignment.Id
				where seat.TenantId == tenantId && seat.AcademicYearId == yearId && assignment.TenantId == tenantId &&
					assignment.AcademicYearId == yearId && Enumerable.Contains(memberIds, assignment.MemberId) &&
					seat.CreationTime >= start && seat.CreationTime < end && (!routeId.HasValue || assignment.RouteId == routeId) &&
					(direction == "Both" || seat.Direction == direction)
				orderby seat.CreationTime descending, seat.Id
				select new { seat.Id, seat.AssignmentId, seat.ScheduledTripId, seat.Direction, seat.EffectiveFrom,
					seat.CreationTime, assignment.MemberId, assignment.RouteId }).Take(PreviewSize));
			result.AddRange(recentSeats.Select(row => new TransportDashboardActivityDto($"seat:{row.Id}", "Seat assigned",
				memberById[row.MemberId].DisplayName, Utc(row.CreationTime),
				new("seating", row.AssignmentId, row.RouteId, row.ScheduledTripId, row.Direction, DateOnly.FromDateTime(row.EffectiveFrom)))));
		}
		if (canViewVehicles)
		{
			result.AddRange(vehicles.Where(vehicle => vehicle.CreationTime >= start && vehicle.CreationTime < end)
				.OrderByDescending(vehicle => vehicle.CreationTime).ThenBy(vehicle => vehicle.Id).Take(PreviewSize)
				.Select(vehicle => new TransportDashboardActivityDto($"vehicle:{vehicle.Id}", "Vehicle registered", vehicle.RegistrationNo,
					Utc(vehicle.CreationTime), new("vehicle", vehicle.Id))));
		}
		result.AddRange(dayRuns.Where(run => run.ClosedAt >= Utc(start) && run.ClosedAt < Utc(end))
			.OrderByDescending(run => run.ClosedAt).ThenBy(run => run.Id).Take(PreviewSize)
			.Select(run => new TransportDashboardActivityDto($"attendance:{run.Id}", "Attendance completed", run.RouteName,
				run.ClosedAt!.Value, new("attendance", run.ScheduledTripId, knownTrips.GetValueOrDefault(run.ScheduledTripId)?.RouteId,
					run.ScheduledTripId, run.Direction, run.ServiceDate))));

		return result.OrderByDescending(item => item.OccurredAt).ThenBy(item => item.Id, StringComparer.Ordinal).Take(PreviewSize).ToArray();
	}

	private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
