using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportAttendancePlanningReader(
	IRepository<TransportScheduledTrip, Guid> trips,
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportVehicle, Guid> vehicles,
	IRepository<TransportScheduledTripStop, Guid> tripStops,
	IRepository<TransportStop, Guid> stops,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportMember, Guid> members,
	IRepository<TransportLegacyTripLink, Guid> legacyLinks,
	TransportRequestStudentIdentityReader studentIdentity,
	ICurrentTenant tenant,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	public async Task<IQueryable<Plan>> GetPlansAsync(Guid academicYearId, DateOnly date, IQueryable<TransportScheduledTrip>? visibleTrips = null)
	{
		var tripQuery = visibleTrips ?? await trips.GetQueryableAsync();
		var routeQuery = await routes.GetQueryableAsync();
		var vehicleQuery = (await vehicles.GetQueryableAsync()).Where(vehicle => vehicle.AcademicYearId == academicYearId);
		var weekday = (int)date.DayOfWeek;
		return from trip in tripQuery
			   join route in routeQuery on trip.RouteId equals route.Id
			   join vehicle in vehicleQuery on trip.VehicleId equals (Guid?)vehicle.Id into vehicleJoin
			   from vehicle in vehicleJoin.DefaultIfEmpty()
			   where trip.AcademicYearId == academicYearId && route.AcademicYearId == academicYearId
				   && route.Status == TransportRecordStatus.Active && trip.PublishedAt.HasValue
				   && !trip.NeedsReview && Enumerable.Contains(trip.OperatingDays, weekday)
			   select new Plan { Trip = trip, Route = route, Vehicle = vehicle == null ? null : vehicle.RegistrationNo };
	}

	public async Task<Plan> GetPlanAsync(Guid academicYearId, DateOnly date, Guid tripId)
	{
		var query = await GetPlansAsync(academicYearId, date);
		return await queries.SingleOrDefaultAsync(query.Where(plan => plan.Trip.Id == tripId))
			?? throw new EntityNotFoundException(typeof(TransportScheduledTrip), tripId);
	}

	public async Task<TransportAttendanceDetailDto> BuildRosterAsync(Plan plan, DateOnly date)
	{
		var trip = plan.Trip;
		var academicYearId = trip.AcademicYearId ?? throw new BusinessException(TransportErrorCodes.AttendanceInvalidSetup);
		var stopQuery = (await stops.GetQueryableAsync()).Where(stop => stop.AcademicYearId == academicYearId);
		var ordered = await queries.ToListAsync(from link in await tripStops.GetQueryableAsync()
			join stop in stopQuery on link.StopId equals stop.Id into configured
			from stop in configured.DefaultIfEmpty()
			where link.ScheduledTripId == trip.Id
			orderby link.Order
			select new
			{
				Id = link.StopId,
				Name = stop == null ? null : stop.StopName,
				Active = stop != null && stop.Status == TransportRecordStatus.Active,
				Time = link.ArrivalTime ?? link.DepartureTime
			});
		if (trip.Direction is not ("Pickup" or "Drop") || trip.StartTime is null || trip.EndTime is null
			|| trip.EndTime <= trip.StartTime || ordered.Any(stop => !stop.Active))
			throw new BusinessException(TransportErrorCodes.AttendanceInvalidSetup);

		var pickup = trip.Direction == "Pickup";
		var routeEndpoints = plan.Route.GetPlanningEndpoints();
		var terminal = pickup ? routeEndpoints?.PickupEnd : routeEndpoints?.DropStart;
		var terminalId = terminal?.StopId ?? Guid.Empty;
		var school = new TransportAttendanceStop(terminalId, terminal?.Label ?? "School bus gate",
			pickup ? trip.EndTime : trip.StartTime, !pickup);
		var neighborhoodStops = ordered.Where(stop => stop.Id != terminalId)
			.Select(stop => new TransportAttendanceStop(stop.Id, stop.Name!, stop.Time, pickup)).ToArray();
		if (neighborhoodStops.Length == 0)
			throw new BusinessException(TransportErrorCodes.AttendanceInvalidSetup);
		var sequence = pickup ? neighborhoodStops.Append(school).ToArray() : neighborhoodStops.Prepend(school).ToArray();
		var eligibleStops = neighborhoodStops.Select(stop => stop.Id).ToArray();
		var serviceDate = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var memberQuery = await members.GetQueryableAsync();
		var links = await legacyLinks.GetQueryableAsync();
		var routeService = (plan.Route.PlanningServiceDirection ?? plan.Route.RouteType).Trim().ToLowerInvariant();
		var legacyDirectionAllowed = pickup
			? routeService is not ("drop" or "drop only")
			: routeService is not ("pickup" or "pickup only");
		var candidateRiders = await queries.ToListAsync(from assignment in await assignments.GetQueryableAsync()
			join member in memberQuery on assignment.MemberId equals member.Id
			let legacy = !assignment.PickupStopId.HasValue && !assignment.DropStopId.HasValue
			let directionalStop = legacy && legacyDirectionAllowed ? (Guid?)assignment.StopId : pickup ? assignment.PickupStopId : assignment.DropStopId
			where assignment.AcademicYearId == academicYearId && member.AcademicYearId == academicYearId
				&& member.MemberType == TransportMemberType.Student && member.StudentId != null
				&& assignment.RouteId == trip.RouteId && assignment.EffectiveFrom <= serviceDate
				&& (assignment.EffectiveTo == null || assignment.EffectiveTo > serviceDate)
				&& directionalStop.HasValue && Enumerable.Contains(eligibleStops, directionalStop.Value)
				&& (!links.Any(link => link.AssignmentId == assignment.Id && link.AcademicYearId == academicYearId && link.Direction == trip.Direction && link.Reviewed)
					|| links.Any(link => link.AssignmentId == assignment.Id && link.AcademicYearId == academicYearId
						&& link.Direction == trip.Direction && link.ScheduledTripId == trip.Id && link.Reviewed))
			orderby assignment.EffectiveFrom descending, member.DisplayName, assignment.Id
			select new { member.Id, member.StudentId, member.DisplayName, member.ClassName, member.DivisionName, StopId = directionalStop!.Value });
		var riders = candidateRiders.DistinctBy(member => member.StudentId).OrderBy(member => member.DisplayName)
			.Select(member => new TransportAttendanceRider(member.Id, member.DisplayName, member.ClassName,
				member.DivisionName, pickup ? member.StopId : terminalId, pickup ? terminalId : member.StopId)).ToArray();
		return new(plan.ToDto(), null, sequence, riders);
	}

	// Enrich only riders already authorized by the trip/run access check. This is a read
	// projection so older saved attendance snapshots remain usable without rewriting them.
	internal async Task<TransportAttendanceDetailDto> WithMemberCodesAsync(Guid yearId, TransportAttendanceDetailDto detail)
	{
		var memberIds = detail.Riders.Select(rider => rider.MemberId).Distinct().ToArray();
		if (memberIds.Length == 0) return detail;
		var sources = await queries.ToListAsync((await members.GetQueryableAsync())
			.Where(member => member.TenantId == tenant.Id && member.AcademicYearId == yearId &&
				member.MemberType == TransportMemberType.Student && member.StudentId.HasValue && Enumerable.Contains(memberIds, member.Id))
			.Select(member => new { member.Id, StudentId = member.StudentId!.Value, member.MemberCode }));
		var identities = await studentIdentity.GetAsync(yearId, sources.Select(source => source.StudentId).Distinct().ToArray());
		var codes = sources.ToDictionary(source => source.Id, source =>
			TransportRequestStudentIdentityReader.ResolveMemberCode(identities.GetValueOrDefault(source.StudentId), source.MemberCode));
		return detail with { Riders = detail.Riders.Select(rider => rider with { MemberCode = codes.GetValueOrDefault(rider.MemberId) }).ToArray() };
	}

	public sealed class Plan
	{
		public required TransportScheduledTrip Trip { get; init; }
		public required TransportRoute Route { get; init; }
		public string? Vehicle { get; init; }

		public TransportAttendanceTripDto ToDto() =>
			new(Trip.Id, Route.RouteName, Trip.Name, Trip.Direction, Vehicle, Trip.StartTime, Trip.EndTime, "Scheduled");
	}
}
