using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubmodulePermissions.Transport.RouteManagement.MigrationReview)]
[RemoteService(false)]
public class TransportLegacyRouteMigrationAppService(
	TransportAcademicScope academicScope,
	IRepository<TransportRoute, Guid> routeRepository,
	IRepository<TransportRouteStop, Guid> routeStopRepository,
	IRepository<TransportStop, Guid> stopRepository,
	IRepository<TransportMemberRouteAssignment, Guid> assignmentRepository,
	IRepository<TransportMember, Guid> memberRepository,
	IStudentRepository studentRepository,
	IRepository<TransportApplication, Guid> applicationRepository,
	IRepository<TransportScheduledTrip, Guid> tripRepository,
	IRepository<TransportScheduledTripStop, Guid> tripStopRepository,
	IRepository<TransportLegacyTripLink, Guid> linkRepository,
	StudentScopeAccessService scopeAccess,
	NotificationSchoolTimeZone schoolTimeZone,
	ITransportSettingsDependencyLock dependencyLock
) : ApplicationService, ITransportLegacyRouteMigrationAppService
{
	public virtual async Task<TransportLegacyRouteMigrationReportDto> PreviewAsync(Guid academicYearId, Guid routeId)
	{
		var plan = await BuildPlanAsync(academicYearId, routeId);
		return plan.Report;
	}

	[UnitOfWork(true)]
	public virtual async Task<TransportLegacyRouteMigrationReportDto> ApplyAsync(Guid academicYearId, Guid routeId)
	{
		await academicScope.EnsureAsync(academicYearId, nameof(ApplyAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var plan = await BuildPlanAsync(academicYearId, routeId);
		if (plan.Trips.Count > 0)
			await tripRepository.InsertManyAsync(plan.Trips);
		if (plan.Stops.Count > 0)
			await tripStopRepository.InsertManyAsync(plan.Stops);
		if (plan.Links.Count > 0)
			await linkRepository.InsertManyAsync(plan.Links);

		var createdLinks = plan.Links.ToLookup(link => link.AssignmentId);
		foreach (var review in plan.Report.ReviewItems)
		{
			review.ExistingScheduledTripIds = review.ExistingScheduledTripIds
				.Concat(createdLinks[review.AssignmentId].Select(link => link.ScheduledTripId)).ToArray();
		}
		plan.Report.CreatedTrips = plan.Trips.Count;
		plan.Report.CreatedLinks = plan.Links.Count;
		plan.Report.TripsToCreate = 0;
		plan.Report.LinksToCreate = 0;
		return plan.Report;
	}

	[UnitOfWork(true)]
	public virtual async Task ResolveAsync(
		Guid academicYearId, Guid routeId, Guid assignmentId, ResolveTransportLegacyTripLinkDto input)
	{
		await academicScope.EnsureAsync(academicYearId, nameof(ResolveAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var route = await GetScopedRouteAsync(academicYearId, routeId);
		var tenantId = route.TenantId!.Value;
		var riders = await GetScopedRidersAsync(route, assignmentId);
		var rider = await AsyncExecuter.FirstOrDefaultAsync(riders)
			?? throw new EntityNotFoundException(typeof(TransportMemberRouteAssignment), assignmentId);
		var assignment = rider.Assignment;
		if (!await stopRepository.AnyAsync(stop => stop.Id == assignment.StopId && stop.TenantId == tenantId &&
			stop.AcademicYearId == academicYearId && stop.Status == TransportRecordStatus.Active) ||
			!await routeStopRepository.AnyAsync(stop => stop.TenantId == tenantId && stop.RouteId == routeId &&
				stop.StopId == assignment.StopId))
			throw InvalidTripLink(assignmentId);

		var tripIds = input.ScheduledTripIds.Distinct().ToArray();
		if (tripIds.Length is < 1 or > 2 || tripIds.Length != input.ScheduledTripIds.Length)
			throw InvalidTripLink(assignmentId);

		var trips = await tripRepository.GetListAsync(trip =>
			trip.TenantId == tenantId && trip.AcademicYearId == academicYearId && trip.RouteId == routeId &&
			Enumerable.Contains(tripIds, trip.Id));
		var matchingStops = await tripStopRepository.GetListAsync(stop =>
			stop.TenantId == tenantId && stop.StopId == assignment.StopId && Enumerable.Contains(tripIds, stop.ScheduledTripId));
		var linkedStopCount = matchingStops.Select(stop => stop.ScheduledTripId).Distinct().Count();
		if (trips.Count != tripIds.Length || linkedStopCount != tripIds.Length ||
			trips.Select(trip => trip.Direction).Distinct(StringComparer.Ordinal).Count() != trips.Count)
			throw InvalidTripLink(assignmentId);

		var approvedApplication = assignment.ApplicationId is Guid applicationId ? await applicationRepository.FindAsync(applicationId) : null;
		var expectedDirections = ReadApprovedDirections(assignment, approvedApplication);
		if (expectedDirections.Length > 0 &&
			!trips.Select(trip => trip.Direction).ToHashSet(StringComparer.Ordinal).SetEquals(expectedDirections))
			throw InvalidTripLink(assignmentId);

		var existing = await linkRepository.GetListAsync(link =>
			link.TenantId == tenantId && link.AcademicYearId == academicYearId && link.AssignmentId == assignmentId);
		if (existing.Exists(link => !tripIds.Contains(link.ScheduledTripId)))
			throw InvalidTripLink(assignmentId);

		foreach (var trip in trips)
		{
			var current = existing.SingleOrDefault(link => link.ScheduledTripId == trip.Id);
			if (current is null)
			{
				await linkRepository.InsertAsync(NewLink(tenantId, academicYearId, assignment.Id, trip, reviewed: true));
			}
			else if (!current.Reviewed)
			{
				current.ConfirmReview();
				await linkRepository.UpdateAsync(current);
			}
		}
	}

	private async Task<MigrationPlan> BuildPlanAsync(Guid academicYearId, Guid routeId)
	{
		var route = await GetScopedRouteAsync(academicYearId, routeId);
		var tenantId = route.TenantId!.Value;
		var directions = ReadDirections(route.RouteType);
		var trips = await tripRepository.GetListAsync(trip =>
			trip.TenantId == tenantId && trip.AcademicYearId == academicYearId && trip.RouteId == routeId);
		var existingTripIds = trips.Select(trip => trip.Id).ToArray();
		var existingStops = (await tripStopRepository.GetListAsync(stop =>
			stop.TenantId == tenantId && Enumerable.Contains(existingTripIds, stop.ScheduledTripId))).ToLookup(stop => stop.ScheduledTripId);

		var additions = new List<TransportScheduledTrip>();
		var newStops = new List<TransportScheduledTripStop>();
		var routeStops = await GetActiveRouteStopsAsync(route);
		var activeStopIds = routeStops.Select(stop => stop.StopId).ToHashSet();
		if (!route.IsPlanningDraft && route.PublishedAt is null && route.Status == TransportRecordStatus.Active)
		{
			var timezone = await schoolTimeZone.GetAsync();
			foreach (var direction in directions.Where(direction => trips.All(trip => trip.LegacyDirection != direction)))
			{
				var (start, end) = ReadTimeWindow(route, direction, timezone);
				var trip = new TransportScheduledTrip(GuidGenerator.Create(), tenantId, Guid.Empty, routeId,
					$"Legacy {direction}", direction, [], start, end, null, null, null, null, true, direction);
				trip.SetAcademicYear(academicYearId);
				additions.Add(trip);
				foreach (var routeStop in routeStops)
				{
					var (arrival, departure) = ReadStopTimes(routeStop, start, end, directions.Length, timezone);
					newStops.Add(new TransportScheduledTripStop(GuidGenerator.Create(), tenantId, trip.Id,
						routeStop.StopId, routeStop.StopSequence, arrival, departure));
				}
			}
		}

		var newStopLookup = newStops.ToLookup(stop => stop.ScheduledTripId);
		var candidates = trips.Concat(additions).Select(trip => new TripCandidate(trip,
			existingStops[trip.Id].Concat(newStopLookup[trip.Id]).Select(stop => stop.StopId).Where(activeStopIds.Contains).ToHashSet())).ToList();
		var (links, reviews) = await PlanLinksAsync(route, candidates);
		return new MigrationPlan(additions, newStops, links, new TransportLegacyRouteMigrationReportDto
		{
			RouteId = routeId,
			TripsToCreate = additions.Count,
			LinksToCreate = links.Count,
			ScheduleNeedsReview = (directions.Length == 0 && trips.Count == 0) ||
				candidates.Any(candidate => candidate.Trip.NeedsReview),
			ReviewItems = reviews
		});
	}

	private async Task<(List<TransportLegacyTripLink> Links, List<TransportLegacyRouteReviewItemDto> Reviews)> PlanLinksAsync(
		TransportRoute route, IReadOnlyCollection<TripCandidate> candidates)
	{
		var tenantId = route.TenantId!.Value;
		var yearId = route.AcademicYearId ?? throw new AbpAuthorizationException();
		var riders = await AsyncExecuter.ToListAsync(await GetScopedRidersAsync(route));
		var applicationIds = riders.Where(rider => rider.Assignment.ApplicationId.HasValue)
			.Select(rider => rider.Assignment.ApplicationId!.Value).Distinct().ToArray();
		var assignmentIds = riders.Select(rider => rider.Assignment.Id).ToArray();
		var applications = (await applicationRepository.GetListAsync(application =>
			application.TenantId == tenantId && application.AcademicYearId == yearId &&
			Enumerable.Contains(applicationIds, application.Id))).ToDictionary(application => application.Id);
		var existing = (await linkRepository.GetListAsync(link =>
			link.TenantId == tenantId && link.AcademicYearId == yearId &&
			Enumerable.Contains(assignmentIds, link.AssignmentId))).ToLookup(link => link.AssignmentId);

		var links = new List<TransportLegacyTripLink>();
		var reviews = new List<TransportLegacyRouteReviewItemDto>();
		foreach (var rider in riders)
		{
			var assignment = rider.Assignment;
			var current = existing[assignment.Id];
			if (current.Any(link => link.Reviewed)) continue;
			applications.TryGetValue(assignment.ApplicationId.GetValueOrDefault(), out var application);
			var directions = ReadApprovedDirections(assignment, application);
			if (directions.Length == 0)
			{
				reviews.Add(ReviewItem(rider, current, "DirectionNeedsReview", directions));
				continue;
			}

			var tripNeedsReview = false;
			foreach (var direction in directions.Where(direction => current.All(link => link.Direction != direction)))
			{
				var matches = candidates.Where(candidate => candidate.Trip.Direction == direction &&
					candidate.StopIds.Contains(assignment.StopId)).Take(2).ToArray();
				if (matches.Length == 1)
					links.Add(NewLink(tenantId, yearId, assignment.Id, matches[0].Trip));
				else
					tripNeedsReview = true;
			}
			if (tripNeedsReview)
				reviews.Add(ReviewItem(rider, current, "TripNeedsReview", directions));
		}

		return (links, reviews);
	}

	private async Task<IQueryable<LegacyRider>> GetScopedRidersAsync(TransportRoute route, Guid? assignmentId = null)
	{
		var assignments = await assignmentRepository.GetQueryableAsync();
		var members = await memberRepository.GetQueryableAsync();
		var students = await scopeAccess.ApplyCurrentUserScopeAsync(await studentRepository.GetQueryableWithoutAutoIncludesAsync());
		return from assignment in assignments
			join member in members on assignment.MemberId equals member.Id
			where assignment.TenantId == route.TenantId && assignment.AcademicYearId == route.AcademicYearId &&
				assignment.RouteId == route.Id && assignment.EffectiveTo == null &&
				(!assignmentId.HasValue || assignment.Id == assignmentId.Value) &&
				member.TenantId == route.TenantId && member.AcademicYearId == route.AcademicYearId &&
				member.Status == TransportMemberStatus.Active && member.CurrentRouteId == route.Id &&
				member.CurrentStopId == assignment.StopId &&
				(member.MemberType == TransportMemberType.Employee ||
					(member.StudentId.HasValue && students.Any(student => student.Id == member.StudentId.Value)))
			select new LegacyRider(assignment, member.DisplayName);
	}

	private async Task<List<TransportRouteStop>> GetActiveRouteStopsAsync(TransportRoute route)
	{
		var routeStops = await routeStopRepository.GetListAsync(stop => stop.TenantId == route.TenantId && stop.RouteId == route.Id);
		var stopIds = routeStops.Select(stop => stop.StopId).Distinct().ToArray();
		var stops = await stopRepository.GetListAsync(stop => stop.TenantId == route.TenantId &&
			stop.AcademicYearId == route.AcademicYearId && stop.Status == TransportRecordStatus.Active &&
			Enumerable.Contains(stopIds, stop.Id));
		var activeStopIds = stops.Select(stop => stop.Id).ToHashSet();
		return routeStops.Where(stop => activeStopIds.Contains(stop.StopId)).OrderBy(stop => stop.StopSequence).ToList();
	}

	private async Task<TransportRoute> GetScopedRouteAsync(Guid academicYearId, Guid routeId)
	{
		if (CurrentTenant.Id is not Guid tenantId || tenantId == Guid.Empty) throw new AbpAuthorizationException();
		await academicScope.EnsureAsync(academicYearId, nameof(TransportLegacyRouteMigrationAppService));
		var route = await routeRepository.FindAsync(routeId);
		if (route is null || route.TenantId != tenantId || route.AcademicYearId != academicYearId)
			throw new EntityNotFoundException(typeof(TransportRoute), routeId);
		return route;
	}

	private TransportLegacyTripLink NewLink(
		Guid tenantId, Guid academicYearId, Guid assignmentId, TransportScheduledTrip trip, bool reviewed = false)
	{
		var link = new TransportLegacyTripLink(GuidGenerator.Create(), tenantId, Guid.Empty, assignmentId, trip.Id, trip.Direction, reviewed);
		link.SetAcademicYear(academicYearId);
		return link;
	}

	private static BusinessException InvalidTripLink(Guid assignmentId) =>
		new BusinessException(TransportErrorCodes.ApplicationRouteStopInvalid).WithData("AssignmentId", assignmentId);

	private static TransportLegacyRouteReviewItemDto ReviewItem(
		LegacyRider rider, IEnumerable<TransportLegacyTripLink> links, string reason, string[] expectedDirections) =>
		new()
		{
			AssignmentId = rider.Assignment.Id,
			StopId = rider.Assignment.StopId,
			MemberName = rider.MemberName,
			Reason = reason,
			ExpectedDirections = expectedDirections,
			ExistingScheduledTripIds = links.Select(link => link.ScheduledTripId).ToArray()
		};

	private static string[] ReadApprovedDirections(
		TransportMemberRouteAssignment assignment, TransportApplication? application)
	{
		if (application is null || application.Id != assignment.ApplicationId ||
			application.TenantId != assignment.TenantId || application.AcademicYearId != assignment.AcademicYearId ||
			application.Status != TransportApplicationStatus.Approved || application.MemberId != assignment.MemberId ||
			application.AssignedRouteId != assignment.RouteId || application.AssignedStopId != assignment.StopId)
			return [];
		return ReadDirections(application.PickupType);
	}

	private static string[] ReadDirections(string? value) => value?.Trim().ToLowerInvariant() switch
	{
		"pickup" => ["Pickup"],
		"drop" => ["Drop"],
		"both" => ["Pickup", "Drop"],
		_ => []
	};

	private static (TimeOnly? Start, TimeOnly? End) ReadTimeWindow(TransportRoute route, string direction, TimeZoneInfo timezone)
	{
		var pickup = string.Equals(direction, "Pickup", StringComparison.Ordinal);
		var start = ToLocalTime(pickup ? route.PickupStartTime : route.DropoffStartTime, timezone);
		var end = ToLocalTime(pickup ? route.PickupEndTime : route.DropoffEndTime, timezone);
		return start.HasValue && end.HasValue && start.Value < end.Value ? (start, end) : (null, null);
	}

	private static (TimeOnly? Arrival, TimeOnly? Departure) ReadStopTimes(
		TransportRouteStop stop, TimeOnly? start, TimeOnly? end, int directionCount, TimeZoneInfo timezone)
	{
		if (directionCount != 1 || !start.HasValue || !end.HasValue) return (null, null);
		var arrival = ToLocalTime(stop.ExpectedArrivalTime, timezone);
		if (!arrival.HasValue || arrival.Value < start.Value || arrival.Value > end.Value) return (null, null);
		var departure = ToLocalTime(stop.ExpectedDepartureTime, timezone);
		return (arrival, departure >= arrival && departure <= end ? departure : null);
	}

	private static TimeOnly? ToLocalTime(DateTimeOffset? value, TimeZoneInfo timezone) =>
		value.HasValue ? TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(value.Value, timezone).DateTime) : null;

	private sealed record LegacyRider(TransportMemberRouteAssignment Assignment, string MemberName);

	private sealed record TripCandidate(TransportScheduledTrip Trip, HashSet<Guid> StopIds);

	private sealed record MigrationPlan(
		List<TransportScheduledTrip> Trips, List<TransportScheduledTripStop> Stops,
		List<TransportLegacyTripLink> Links, TransportLegacyRouteMigrationReportDto Report);
}
