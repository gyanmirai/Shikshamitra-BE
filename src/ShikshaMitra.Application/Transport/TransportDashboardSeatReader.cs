using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Transport;

public class TransportDashboardSeatReader(
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportScheduledTrip, Guid> trips,
	IRepository<TransportScheduledTripStop, Guid> tripStops,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportMember, Guid> members,
	IRepository<TransportLegacyTripLink, Guid> links,
	IRepository<TransportSeatAllocation, Guid> seats,
	IStudentRepository students,
	StudentScopeAccessService studentScope,
	StudentRecordsEnrollmentScopeService enrollmentScope,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<TransportDashboardSeatState> ReadAsync(Guid tenantId, Guid yearId, DateOnly date,
		Guid? routeId, string direction)
	{
		var timestamp = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var routeRows = await queries.ToListAsync((await routes.GetQueryableAsync()).Where(route =>
			route.TenantId == tenantId && route.AcademicYearId == yearId && route.Status == TransportRecordStatus.Active &&
			!route.IsPlanningDraft && (!routeId.HasValue || route.Id == routeId)));
		var routeIds = routeRows.Select(route => route.Id).ToArray();
		if (routeIds.Length == 0) return new(0, 0, []);
		var schedules = await trips.GetListAsync(trip => trip.TenantId == tenantId && trip.AcademicYearId == yearId &&
			Enumerable.Contains(routeIds, trip.RouteId) && trip.PublishedAt.HasValue && !trip.NeedsReview &&
			(trip.Direction == "Pickup" || trip.Direction == "Drop"));
		var tripIds = schedules.Select(trip => trip.Id).ToArray();
		if (tripIds.Length == 0) return new(0, 0, []);
		var stops = (await tripStops.GetListAsync(stop => stop.TenantId == tenantId &&
			Enumerable.Contains(tripIds, stop.ScheduledTripId))).ToLookup(stop => stop.ScheduledTripId);
		var memberQuery = (await members.GetQueryableAsync()).Where(member => member.TenantId == tenantId &&
			member.AcademicYearId == yearId && member.StudentId.HasValue);
		if (!await studentScope.CurrentUserHasAcademicYearWideScopeAsync(yearId))
		{
			var scoped = await studentScope.ApplyCurrentUserScopeAsync(await students.GetQueryableWithoutAutoIncludesAsync());
			var enrollments = await enrollmentScope.GetQueryableAsync();
			var visible = scoped.Where(student => student.AcademicYearId == yearId).Select(student => student.Id)
				.Union(enrollments.Where(enrollment => enrollment.AcademicYearId == yearId).Select(enrollment => enrollment.StudentId));
			memberQuery = memberQuery.Where(member => visible.Contains(member.StudentId!.Value));
		}
		var assignmentQuery = (await assignments.GetQueryableAsync()).Where(assignment => assignment.TenantId == tenantId &&
			assignment.AcademicYearId == yearId && Enumerable.Contains(routeIds, assignment.RouteId) &&
			assignment.EffectiveFrom <= timestamp && (assignment.EffectiveTo == null || assignment.EffectiveTo > timestamp));
		var riders = await queries.ToListAsync(from assignment in assignmentQuery
			join member in memberQuery on assignment.MemberId equals member.Id
			select new TransportSeatingReader.Rider(assignment, member));
		var assignmentIds = riders.Select(row => row.Assignment.Id).ToArray();
		if (assignmentIds.Length == 0) return new(0, 0, []);
		var reviewedLinks = await links.GetListAsync(link => link.TenantId == tenantId && link.AcademicYearId == yearId &&
			link.Reviewed && Enumerable.Contains(assignmentIds, link.AssignmentId));
		var occupied = await seats.GetListAsync(seat => seat.TenantId == tenantId && seat.AcademicYearId == yearId &&
			Enumerable.Contains(assignmentIds, seat.AssignmentId) && seat.EffectiveFrom <= timestamp &&
			(seat.EffectiveTo == null || seat.EffectiveTo > timestamp));
		return Evaluate(routeRows, schedules, stops, riders, reviewedLinks, occupied, direction);
	}

	internal static TransportDashboardSeatState Evaluate(IReadOnlyCollection<TransportRoute> routes,
		IReadOnlyCollection<TransportScheduledTrip> schedules, ILookup<Guid, TransportScheduledTripStop> stops,
		IReadOnlyCollection<TransportSeatingReader.Rider> riders, IReadOnlyCollection<TransportLegacyTripLink> reviewedLinks,
		IReadOnlyCollection<TransportSeatAllocation> occupied, string direction)
	{
		var missing = new List<TransportDashboardSeatMissing>();
		var required = 0;
		var assigned = 0;
		var timings = schedules.ToLookup(trip => trip.RouteId);
		var ridersByRoute = riders.Where(rider => rider.Member.StudentId.HasValue).ToLookup(rider => rider.Assignment.RouteId);
		var linksByAssignment = reviewedLinks.ToLookup(link => link.AssignmentId);
		var assignedSeats = occupied.Select(seat => (seat.AssignmentId, seat.ScheduledTripId)).ToHashSet();
		foreach (var route in routes)
		{
			var routeTimings = timings[route.Id].Select(trip => new TransportSeatingReader.Timing(trip, null, null,
				stops[trip.Id].Select(stop => stop.StopId).ToArray())).ToList();
			foreach (var rider in ridersByRoute[route.Id])
			{
				// Seat readiness is deliberately the same stop/legacy-link eligibility as the owning workspace.
				var context = new TransportSeatingReader.Context(routeTimings, [rider],
					linksByAssignment[rider.Assignment.Id].ToList(), [], [rider.Assignment.Id]);
				foreach (var timing in TransportSeatingReader.EligibleTimings(context, rider)
					.Where(timing => direction == "Both" || timing.Trip.Direction == direction))
				{
					required++;
					if (assignedSeats.Contains((rider.Assignment.Id, timing.Trip.Id))) assigned++;
					else missing.Add(new(rider.Assignment, rider.Member, route, timing.Trip));
				}
			}
		}
		return new(required, assigned, missing);
	}
}

internal sealed record TransportDashboardSeatMissing(TransportMemberRouteAssignment Assignment, TransportMember Member,
	TransportRoute Route, TransportScheduledTrip Trip);

internal sealed record TransportDashboardSeatState(int Required, int Assigned, List<TransportDashboardSeatMissing> Rows)
{
	internal int Unassigned => Rows.Count;
}
