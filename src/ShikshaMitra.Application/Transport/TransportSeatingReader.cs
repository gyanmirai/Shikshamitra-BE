using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportSeatingReader(
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportScheduledTrip, Guid> trips,
	IRepository<TransportScheduledTripStop, Guid> tripStops,
	IRepository<TransportVehicle, Guid> vehicles,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportMember, Guid> members,
	IRepository<TransportSeatAllocation, Guid> seats,
	IReadOnlyRepository<TransportVehicleSeatLayout, Guid> layoutVersions,
	IRepository<TransportLegacyTripLink, Guid> legacyLinks,
	IRepository<TransportStop, Guid> stops,
	TransportVehicleSeatLayoutWriter layouts,
	IStudentRepository students,
	TransportRequestStudentIdentityReader studentIdentity,
	StudentScopeAccessService studentScope,
	StudentRecordsEnrollmentScopeService enrollmentScope,
	IAsyncQueryableExecuter queries,
	ICurrentTenant tenant) : ITransientDependency
{
	internal sealed record Timing(TransportScheduledTrip Trip, TransportVehicle? Vehicle,
		VehicleSeatLayoutDto? Layout, Guid[] StopIds)
	{
		public int Capacity => Math.Max(0, Math.Min(Trip.SeatCapacity ?? 0,
			Layout?.Definition.UsableCapacity - Layout?.Definition.StaffCapacity ?? 0));
		public bool IsReady => Vehicle?.Status == TransportVehicleStatus.Active && Layout != null && Capacity > 0;
	}
	internal sealed record Rider(TransportMemberRouteAssignment Assignment, TransportMember Member);
	internal sealed record Context(List<Timing> Timings, List<Rider> Riders, List<TransportLegacyTripLink> Links,
		List<TransportSeatAllocation> Occupied, HashSet<Guid> VisibleAssignments);

	internal async Task<List<TransportSeatingRouteDto>> RoutesAsync(Guid yearId) => await queries.ToListAsync(
		(await routes.GetQueryableAsync()).Where(route => route.AcademicYearId == yearId && route.TenantId == tenant.Id &&
			route.Status == TransportRecordStatus.Active && !route.IsPlanningDraft)
		.OrderBy(route => route.RouteName).Select(route => new TransportSeatingRouteDto(route.Id, route.RouteName)));

	internal async Task<Context> LoadAsync(Guid yearId, Guid routeId, DateTime date, bool includeFuture = false)
	{
		var route = await routes.FindAsync(routeId);
		if (route == null || route.AcademicYearId != yearId || route.TenantId != tenant.Id ||
			route.IsPlanningDraft || route.Status != TransportRecordStatus.Active)
			throw new BusinessException(TransportErrorCodes.SeatAllocationInvalid);
		var schedules = await trips.GetListAsync(trip => trip.AcademicYearId == yearId && trip.RouteId == routeId &&
			trip.PublishedAt.HasValue && !trip.NeedsReview);
		var tripIds = schedules.Select(trip => trip.Id).ToArray();
		var vehicleIds = schedules.Select(trip => trip.VehicleId).OfType<Guid>().Distinct().ToArray();
		var fleet = (await vehicles.GetListAsync(vehicle => vehicle.AcademicYearId == yearId &&
			Enumerable.Contains(vehicleIds, vehicle.Id))).ToDictionary(vehicle => vehicle.Id);
		var snapshots = await layouts.GetCurrentAsync(vehicleIds);
		var stopLinks = (await tripStops.GetListAsync(stop => Enumerable.Contains(tripIds, stop.ScheduledTripId)))
			.ToLookup(stop => stop.ScheduledTripId);
		var timings = schedules.OrderBy(trip => trip.Direction == "Pickup" ? 0 : 1).ThenBy(trip => trip.StartTime)
			.Select(trip => new Timing(trip, trip.VehicleId is Guid id ? fleet.GetValueOrDefault(id) : null,
				trip.VehicleId is Guid vehicleId ? snapshots.GetValueOrDefault(vehicleId) : null,
				stopLinks[trip.Id].Select(stop => stop.StopId).ToArray())).ToList();
		var assignmentQuery = await assignments.GetQueryableAsync();
		var memberQuery = await members.GetQueryableAsync();
		var riders = await queries.ToListAsync(from assignment in assignmentQuery
			join member in memberQuery on assignment.MemberId equals member.Id
			where assignment.AcademicYearId == yearId && member.AcademicYearId == yearId && assignment.RouteId == routeId &&
				(includeFuture || assignment.EffectiveFrom <= date) && (assignment.EffectiveTo == null || assignment.EffectiveTo > date) &&
				(assignment.EffectiveTo == null || assignment.EffectiveTo > assignment.EffectiveFrom)
			select new Rider(assignment, member));
		var assignmentIds = riders.Select(rider => rider.Assignment.Id).ToArray();
		var links = await legacyLinks.GetListAsync(link => link.AcademicYearId == yearId && link.Reviewed &&
			Enumerable.Contains(assignmentIds, link.AssignmentId));
		var occupied = await seats.GetListAsync(seat => seat.AcademicYearId == yearId &&
			Enumerable.Contains(assignmentIds, seat.AssignmentId) && (includeFuture || seat.EffectiveFrom <= date) &&
			(seat.EffectiveTo == null || seat.EffectiveTo > date) && (seat.EffectiveTo == null || seat.EffectiveTo > seat.EffectiveFrom));
		if (!includeFuture)
		{
			// When viewing a past service, keep the actual saved layout rather than overlaying
			// historical allocations onto a vehicle's newer layout.
			var historical = occupied.Where(seat => !snapshots.TryGetValue(seat.VehicleId, out var layout) || layout.Id != seat.LayoutId ||
				timings.All(timing => timing.Trip.Id != seat.ScheduledTripId || timing.Vehicle?.Id != seat.VehicleId)).ToList();
			var historicalLayouts = historical.Select(seat => seat.LayoutId).Distinct().ToArray();
			var historicalVehicles = historical.Select(seat => seat.VehicleId).Distinct().ToArray();
			if (historicalLayouts.Length > 0)
			{
				var versions = (await layoutVersions.GetListAsync(row => Enumerable.Contains(historicalLayouts, row.Id))).ToDictionary(row => row.Id);
				var oldVehicles = (await vehicles.GetListAsync(row => row.AcademicYearId == yearId && Enumerable.Contains(historicalVehicles, row.Id))).ToDictionary(row => row.Id);
				for (var index = 0; index < timings.Count; index++)
				{
					var timing = timings[index];
					var seat = historical.FirstOrDefault(row => row.ScheduledTripId == timing.Trip.Id);
					if (seat != null && versions.TryGetValue(seat.LayoutId, out var old))
						timings[index] = timing with { Vehicle = oldVehicles.GetValueOrDefault(seat.VehicleId), Layout = new(old.Id, old.TemplateId, old.TemplateName, old.VehicleTypeId, old.Version, old.GetDefinition()) };
				}
			}
		}
		var visible = await VisibleAssignmentsAsync(yearId, riders);
		return new Context(timings, riders, links, occupied, visible);
	}

	internal static Timing[] EligibleTimings(Context context, Rider rider)
	{
		var assignment = rider.Assignment;
		var legacy = !assignment.PickupStopId.HasValue && !assignment.DropStopId.HasValue;
		var candidates = context.Timings.Where(timing =>
		{
			var stop = legacy ? assignment.StopId : timing.Trip.Direction == "Pickup" ? assignment.PickupStopId : assignment.DropStopId;
			return stop.HasValue && timing.StopIds.Contains(stop.Value) &&
				(!context.Links.Any(link => link.AssignmentId == assignment.Id && link.Direction == timing.Trip.Direction) ||
				 context.Links.Any(link => link.AssignmentId == assignment.Id && link.ScheduledTripId == timing.Trip.Id));
		});
		// Unreviewed legacy riders matching multiple timings must be resolved before assigning a physical seat.
		return candidates.GroupBy(timing => timing.Trip.Direction).Where(group => group.Count() == 1)
			.SelectMany(group => group).ToArray();
	}

	internal static int StudentCapacity(Context context, Timing timing)
	{
		if (!timing.IsReady) return 0;
		var staffCount = context.Riders.Where(rider => rider.Member.EmployeeId.HasValue &&
			EligibleTimings(context, rider).Any(candidate => candidate.Trip.Id == timing.Trip.Id)).Select(rider => rider.Member.EmployeeId).Distinct().Count();
		return Math.Max(0, Math.Min(timing.Capacity, Math.Min(timing.Trip.SeatCapacity ?? 0, timing.Layout!.Definition.UsableCapacity) - staffCount));
	}

	internal async Task<TransportSeatingWorkspaceDto> WorkspaceAsync(Guid yearId, Guid routeId, DateTime date, bool canEdit)
	{
		var context = await LoadAsync(yearId, routeId, date);
		var studentRiders = context.Riders.Where(rider => rider.Member.StudentId.HasValue).ToList();
		var stopIds = studentRiders.SelectMany(rider => new[] { rider.Assignment.PickupStopId, rider.Assignment.DropStopId,
			rider.Assignment.StopId }).OfType<Guid>().Distinct().ToArray();
		var names = (await stops.GetListAsync(stop => stop.AcademicYearId == yearId && Enumerable.Contains(stopIds, stop.Id)))
			.ToDictionary(stop => stop.Id, stop => stop.StopName);
		string? StopName(Guid? id) => id.HasValue ? names.GetValueOrDefault(id.Value) : null;
		var eligibleByAssignment = context.Riders.ToDictionary(rider => rider.Assignment.Id, rider => EligibleTimings(context, rider));
		var timingRows = context.Timings.Select(timing =>
		{
			var occupied = context.Occupied.Where(seat => seat.ScheduledTripId == timing.Trip.Id).Select(seat =>
				new TransportSeatingOccupancyDto(context.VisibleAssignments.Contains(seat.AssignmentId) ? seat.Id : null,
					context.VisibleAssignments.Contains(seat.AssignmentId) ? seat.AssignmentId : null, seat.Row, seat.Position)).ToArray();
			var approved = studentRiders.Count(rider => eligibleByAssignment[rider.Assignment.Id].Any(candidate => candidate.Trip.Id == timing.Trip.Id));
			return new TransportSeatingTimingDto(timing.Trip.Id, timing.Trip.Direction, timing.Trip.Name,
				timing.Trip.StartTime?.ToString("HH:mm"), timing.Vehicle?.Id, timing.Vehicle?.RegistrationNo, StudentCapacity(context, timing),
				timing.Layout, timing.Vehicle == null ? "Assign a vehicle to this timing." : !timing.IsReady ? "Configure an active vehicle seat layout." : null,
				occupied, approved, timing.StopIds);
		}).ToList();
		var visibleRiders = studentRiders.Where(rider => context.VisibleAssignments.Contains(rider.Assignment.Id)).ToList();
		var identities = await studentIdentity.GetAsync(yearId, visibleRiders.Select(rider => rider.Member.StudentId!.Value).Distinct().ToArray());
		var roster = visibleRiders.OrderBy(rider => rider.Member.DisplayName).Select(rider =>
		{
			var identity = identities.GetValueOrDefault(rider.Member.StudentId!.Value);
			return new TransportSeatingStudentDto(rider.Assignment.Id, rider.Member.StudentId.Value, rider.Member.DisplayName,
				identity?.AssignedClassName ?? rider.Member.ClassName, identity?.DivisionName ?? rider.Member.DivisionName,
				StopName(rider.Assignment.PickupStopId ?? (rider.Assignment.DropStopId == null ? rider.Assignment.StopId : null)),
				StopName(rider.Assignment.DropStopId ?? (rider.Assignment.PickupStopId == null ? rider.Assignment.StopId : null)),
				eligibleByAssignment[rider.Assignment.Id].Select(timing => timing.Trip.Id).ToArray(),
				TransportRequestStudentIdentityReader.ResolveMemberCode(identity, rider.Member.MemberCode));
		}).ToList();
		return new TransportSeatingWorkspaceDto(timingRows, roster, canEdit);
	}

	internal async Task<HashSet<Guid>> VisibleAssignmentsAsync(Guid yearId, List<Rider> riders)
	{
		if (await studentScope.CurrentUserHasAcademicYearWideScopeAsync(yearId))
			return riders.Where(rider => rider.Member.StudentId.HasValue).Select(rider => rider.Assignment.Id).ToHashSet();
		var studentIds = riders.Select(rider => rider.Member.StudentId).OfType<Guid>().Distinct().ToArray();
		var scoped = await studentScope.ApplyCurrentUserScopeAsync(await students.GetQueryableWithoutAutoIncludesAsync());
		var enrollments = await enrollmentScope.GetQueryableAsync();
		var visible = (await queries.ToListAsync(scoped.Where(student => student.AcademicYearId == yearId && Enumerable.Contains(studentIds, student.Id))
			.Select(student => student.Id).Union(enrollments.Where(enrollment => enrollment.AcademicYearId == yearId &&
				Enumerable.Contains(studentIds, enrollment.StudentId)).Select(enrollment => enrollment.StudentId)))).ToHashSet();
		return riders.Where(rider => rider.Member.StudentId is Guid studentId && visible.Contains(studentId))
			.Select(rider => rider.Assignment.Id).ToHashSet();
	}
}
