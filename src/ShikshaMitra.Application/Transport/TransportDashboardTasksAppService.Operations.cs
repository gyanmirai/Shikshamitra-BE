using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;

namespace ShikshaMitra.Transport;

public partial class TransportDashboardTasksAppService
{
	private static readonly string[] DropOnly = ["drop", "drop only", "droponly", "drop-off"];
	private static readonly string[] BothServices = ["both", "pickup & drop", "pickup and drop", "pickupanddrop", "pickup/drop"];

	private async Task<QueueRows> ReadRequestsAsync(ReadScope scope, TransportDashboardTaskPageInput? page)
	{
		var query = (await requests.GetQueryableAsync()).Where(request => request.TenantId == scope.TenantId &&
			request.AcademicYearId == scope.YearId && request.Status == TransportApplicationStatus.Pending &&
			(!scope.RouteId.HasValue || request.PreferredRouteId == scope.RouteId || request.AssignedRouteId == scope.RouteId));
		var employeeIds = (await staffAccess.GetScopedEmployeesAsync()).Select(employee => employee.Id);
		if (await studentScope.CurrentUserHasAcademicYearWideScopeAsync(scope.YearId))
			query = query.Where(request => request.StudentId.HasValue ||
				(request.EmployeeId.HasValue && employeeIds.Contains(request.EmployeeId.Value)));
		else
		{
			var scoped = await studentScope.ApplyCurrentUserScopeAsync(await students.GetQueryableWithoutAutoIncludesAsync());
			var enrollments = await enrollmentScope.GetQueryableAsync();
			var studentIds = scoped.Where(student => student.AcademicYearId == scope.YearId).Select(student => student.Id)
				.Union(enrollments.Where(enrollment => enrollment.AcademicYearId == scope.YearId).Select(enrollment => enrollment.StudentId));
			query = query.Where(request => (request.StudentId.HasValue && studentIds.Contains(request.StudentId.Value)) ||
				(request.EmployeeId.HasValue && employeeIds.Contains(request.EmployeeId.Value)));
		}
		if (scope.Direction == "Pickup")
			query = query.Where(request => request.RequestedPickupStopId.HasValue ||
				(!request.RequestedPickupStopId.HasValue && !request.RequestedDropStopId.HasValue &&
				 (request.PickupType == null || !Enumerable.Contains(DropOnly, request.PickupType.Trim().ToLower()))));
		if (scope.Direction == "Drop")
			query = query.Where(request => request.RequestedDropStopId.HasValue ||
				(!request.RequestedPickupStopId.HasValue && !request.RequestedDropStopId.HasValue && request.PickupType != null &&
				 (Enumerable.Contains(DropOnly, request.PickupType.Trim().ToLower()) || Enumerable.Contains(BothServices, request.PickupType.Trim().ToLower()))));
		var overall = await AsyncExecuter.CountAsync(query);
		if (page == null || overall == 0) return new([], overall, overall);
		var routeQuery = (await routes.GetQueryableAsync()).Where(route => route.TenantId == scope.TenantId && route.AcademicYearId == scope.YearId);
		var projected = from request in query
			join route in routeQuery on request.PreferredRouteId ?? request.AssignedRouteId equals (Guid?)route.Id into routeMatches
			from route in routeMatches.DefaultIfEmpty()
			select new
			{
				request.Id, request.ApplicantName, request.ApplicantClassName, request.ApplicantDivisionName, request.ApplicantRole,
				request.ApplicationType, request.CreationTime, request.PickupType, request.RequestedPickupStopId, request.RequestedDropStopId,
				RouteId = route == null ? (Guid?)null : route.Id, RouteName = route == null ? null : route.RouteName
			};
		var search = page.Search?.Trim().ToLowerInvariant();
		if (!string.IsNullOrEmpty(search))
		{
			var newEnrollment = "new transport".Contains(search, StringComparison.Ordinal);
			var stopChange = "stop change".Contains(search, StringComparison.Ordinal);
			var routeTransfer = "route transfer".Contains(search, StringComparison.Ordinal);
			projected = projected.Where(row => row.ApplicantName.ToLower().Contains(search) ||
				(row.ApplicantClassName != null && row.ApplicantClassName.ToLower().Contains(search)) ||
				(row.ApplicantDivisionName != null && row.ApplicantDivisionName.ToLower().Contains(search)) ||
				(row.ApplicantRole != null && row.ApplicantRole.ToLower().Contains(search)) ||
				(row.RouteName != null && row.RouteName.ToLower().Contains(search)) ||
				(newEnrollment && row.ApplicationType == TransportApplicationType.NewEnrollment) ||
				(stopChange && row.ApplicationType == TransportApplicationType.StopChange) ||
				(routeTransfer && row.ApplicationType == TransportApplicationType.RouteTransfer));
		}
		var total = string.IsNullOrEmpty(search) ? overall : await AsyncExecuter.CountAsync(projected);
		var items = await AsyncExecuter.ToListAsync(projected.OrderByDescending(row => row.CreationTime).ThenBy(row => row.Id)
			.Skip(page.SkipCount).Take(page.MaxResultCount));
		return new(items.Select(row => new TransportDashboardTaskRowDto(row.Id.ToString(), row.ApplicantName,
			FormatClass(row.ApplicantClassName, row.ApplicantDivisionName) ?? row.ApplicantRole, RequestType(row.ApplicationType),
			row.RouteName, RequestDirection(row.PickupType, row.RequestedPickupStopId, row.RequestedDropStopId),
			SchoolDate(row.CreationTime, scope.TimeZone), null, "Pending", new("request", row.Id, row.RouteId))).ToArray(), total, overall);
	}

	private async Task<TransportDashboardTaskRowDto[]> ReadAttendanceAsync(ReadScope scope, bool unmarked)
	{
		if (scope.ServiceDate > scope.Today) return [];
		if (scope.AttendanceRuns == null)
		{
			var tripQuery = (await trips.GetQueryableAsync()).Where(trip => trip.TenantId == scope.TenantId && trip.AcademicYearId == scope.YearId);
			var query = (await runs.GetQueryableAsync()).Where(run => run.TenantId == scope.TenantId &&
				run.AcademicYearId == scope.YearId && run.ServiceDate == scope.ServiceDate &&
				(scope.Direction == "Both" || run.Direction == scope.Direction));
			if (scope.RouteId.HasValue)
				query = query.Where(run => tripQuery.Any(trip => trip.Id == run.ScheduledTripId && trip.RouteId == scope.RouteId));
			scope.AttendanceRuns = await AsyncExecuter.ToListAsync(query);
			var tripIds = scope.AttendanceRuns.Select(run => run.ScheduledTripId).Distinct().ToArray();
			scope.AttendanceRouteIds = tripIds.Length == 0 ? [] :
				(await AsyncExecuter.ToListAsync(tripQuery.Where(trip => Enumerable.Contains(tripIds, trip.Id))
					.Select(trip => new { trip.Id, trip.RouteId }))).ToDictionary(trip => trip.Id, trip => trip.RouteId);
		}
		var recordedRuns = scope.AttendanceRuns;
		var savedRuns = recordedRuns.Where(run => !run.ClosedAt.HasValue).ToArray();
		TransportDashboardTaskTargetDto Target(TransportAttendanceRun run) => new("attendance", run.ScheduledTripId,
			scope.AttendanceRouteIds!.TryGetValue(run.ScheduledTripId, out var routeId) ? routeId : null, run.ScheduledTripId, run.Direction, run.ServiceDate);
		if (!unmarked)
		{
			var incomplete = savedRuns.Where(run => scope.ServiceDate < scope.Today || (run.EndTime.HasValue && run.EndTime.Value <= scope.LocalTime))
				.Select(run => new TransportDashboardTaskRowDto(run.Id.ToString(), run.RouteName, null,
				run.TripName, run.RouteName, run.Direction, run.ServiceDate, run.ServiceDate, "Incomplete", Target(run))).ToList();
			// Only the current day's configured timetable can prove that a service was due and never started.
			// For historical dates retain recorded runs, since route timings may have been edited subsequently.
			if (scope.ServiceDate == scope.Today)
			{
				var recordedTripIds = recordedRuns.Select(run => run.ScheduledTripId).ToHashSet();
				var dueTrips = (await GetPublishedTimingsAsync(scope)).Where(trip =>
					!recordedTripIds.Contains(trip.Id) && IsDueScheduledService(trip, scope.ServiceDate, scope.LocalTime, scope.TimeZone))
					.ToArray();
				var routeIds = dueTrips.Select(trip => trip.RouteId).Distinct().ToArray();
				if (routeIds.Length > 0)
				{
					var routeNames = (await AsyncExecuter.ToListAsync((await routes.GetQueryableAsync()).Where(route =>
						route.TenantId == scope.TenantId && route.AcademicYearId == scope.YearId && Enumerable.Contains(routeIds, route.Id))
						.Select(route => new { route.Id, route.RouteName }))).ToDictionary(route => route.Id, route => route.RouteName);
					incomplete.AddRange(dueTrips.Where(trip => routeNames.ContainsKey(trip.RouteId)).Select(trip =>
						new TransportDashboardTaskRowDto($"scheduled:{trip.Id}", routeNames[trip.RouteId], null, trip.Name,
							routeNames[trip.RouteId], trip.Direction, scope.ServiceDate, scope.ServiceDate, "Not started",
							new("attendance", trip.Id, trip.RouteId, trip.Id, trip.Direction, scope.ServiceDate))));
				}
			}
			return incomplete.ToArray();
		}
		var unmarkedRiders = savedRuns.SelectMany(run => run.GetRiders().Where(rider => !rider.BoardedAt.HasValue &&
			rider.DidNotRideReason == null).Select(rider => (Run: run, Rider: rider))).ToArray();
		var memberIds = unmarkedRiders.Select(row => row.Rider.MemberId).Distinct().ToArray();
		if (memberIds.Length == 0) return [];
		var studentMembers = (await AsyncExecuter.ToListAsync((await members.GetQueryableAsync()).Where(member =>
			member.TenantId == scope.TenantId && member.AcademicYearId == scope.YearId && member.StudentId.HasValue &&
			Enumerable.Contains(memberIds, member.Id)).Select(member => member.Id))).ToHashSet();
		return unmarkedRiders.Where(row => studentMembers.Contains(row.Rider.MemberId)).Select(row => new TransportDashboardTaskRowDto(
			$"{row.Run.Id}:{row.Rider.MemberId}", row.Rider.Name, FormatClass(row.Rider.ClassName, row.Rider.DivisionName),
			row.Run.TripName, row.Run.RouteName, row.Run.Direction, row.Run.ServiceDate, row.Run.ServiceDate, "Unmarked",
			Target(row.Run) with { StopId = row.Rider.BoardingStopId })).ToArray();
	}

	internal static bool IsDueScheduledService(TransportScheduledTrip trip, DateOnly date, TimeOnly localTime, TimeZoneInfo timeZone) =>
		trip.OperatingDays.Contains((int)date.DayOfWeek) && trip.EndTime.HasValue && trip.EndTime.Value <= localTime &&
		trip.PublishedAt.HasValue && trip.PublishedAt.Value <= TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(trip.EndTime.Value), timeZone);

	private async Task<TransportDashboardTaskRowDto[]> ReadSeatsAsync(ReadScope scope)
	{
		var state = await seatReader.ReadAsync(scope.TenantId, scope.YearId, scope.ServiceDate, scope.RouteId, scope.Direction);
		return state.Rows.Select(row => new TransportDashboardTaskRowDto($"{row.Assignment.Id}:{row.Trip.Id}", row.Member.DisplayName,
			FormatClass(row.Member.ClassName, row.Member.DivisionName), row.Trip.Name, row.Route.RouteName,
			row.Trip.Direction, scope.ServiceDate, null, "Unassigned", new("seating", row.Route.Id, row.Route.Id, row.Trip.Id,
				row.Trip.Direction, scope.ServiceDate, AssignmentId: row.Assignment.Id))).ToArray();
	}

	private async Task<TransportDashboardTaskRowDto[]> ReadAssignmentGapsAsync(ReadScope scope)
	{
		var scheduled = await GetPublishedTimingsAsync(scope);
		var vehicleIds = scheduled.Select(trip => trip.VehicleId).OfType<Guid>().Distinct().ToArray();
		var driverIds = scheduled.Select(trip => trip.DriverStaffId).OfType<Guid>().Distinct().ToArray();
		var activeVehicles = (await AsyncExecuter.ToListAsync((await vehicles.GetQueryableAsync()).Where(vehicle =>
			vehicle.TenantId == scope.TenantId && vehicle.AcademicYearId == scope.YearId && vehicle.Status == TransportVehicleStatus.Active &&
			Enumerable.Contains(vehicleIds, vehicle.Id)).Select(vehicle => vehicle.Id))).ToHashSet();
		var activeDrivers = (await AsyncExecuter.ToListAsync(from profile in await staff.GetQueryableAsync()
			join employee in await employees.GetQueryableAsync() on profile.EmployeeId equals employee.Id
			where profile.TenantId == scope.TenantId && profile.AcademicYearId == scope.YearId &&
				profile.Status == TransportStaffStatus.Active && profile.Role == TransportStaffRole.Driver &&
				employee.TenantId == scope.TenantId && (employee.EmployeeStatusType == null || employee.EmployeeStatusType == EmployeeStatusType.Active) &&
				Enumerable.Contains(driverIds, profile.Id)
			select profile.Id)).ToHashSet();
		var routeIds = scheduled.Select(trip => trip.RouteId).Distinct().ToArray();
		var routeNames = (await AsyncExecuter.ToListAsync((await routes.GetQueryableAsync()).Where(route => route.TenantId == scope.TenantId &&
			route.AcademicYearId == scope.YearId && Enumerable.Contains(routeIds, route.Id)).Select(route => new { route.Id, route.RouteName })))
			.ToDictionary(route => route.Id, route => route.RouteName);
		var result = new List<TransportDashboardTaskRowDto>();
		foreach (var trip in scheduled)
		{
			var vehicleMissing = !trip.VehicleId.HasValue || !activeVehicles.Contains(trip.VehicleId.Value);
			var driverMissing = !trip.DriverStaffId.HasValue || !activeDrivers.Contains(trip.DriverStaffId.Value);
			if (!vehicleMissing && !driverMissing) continue;
			var problem = vehicleMissing && driverMissing ? "Vehicle and driver required" : vehicleMissing ? "Active vehicle required" : "Active driver required";
			var name = routeNames.GetValueOrDefault(trip.RouteId, trip.Name);
			result.Add(new(trip.Id.ToString(), name, null, $"{trip.Name} · {problem}", name, trip.Direction,
				null, null, "Pending", new("route", trip.RouteId, trip.RouteId, trip.Id, trip.Direction)));
		}
		return result.ToArray();
	}

	private async Task<TransportScheduledTrip[]> GetPublishedTimingsAsync(ReadScope scope)
	{
		if (scope.PublishedTimings != null) return scope.PublishedTimings;
		var routeQuery = (await routes.GetQueryableAsync()).Where(route => route.TenantId == scope.TenantId &&
			route.AcademicYearId == scope.YearId && route.Status == TransportRecordStatus.Active && !route.IsPlanningDraft &&
			(!scope.RouteId.HasValue || route.Id == scope.RouteId));
		scope.PublishedTimings = (await AsyncExecuter.ToListAsync((await trips.GetQueryableAsync()).Where(trip => trip.TenantId == scope.TenantId &&
			trip.AcademicYearId == scope.YearId && trip.PublishedAt.HasValue && !trip.NeedsReview &&
			(trip.Direction == "Pickup" || trip.Direction == "Drop") && (scope.Direction == "Both" || trip.Direction == scope.Direction) &&
			routeQuery.Any(route => route.Id == trip.RouteId)))).ToArray();
		return scope.PublishedTimings;
	}

	internal static string RequestType(TransportApplicationType type) => type switch
	{
		TransportApplicationType.NewEnrollment => "New transport",
		TransportApplicationType.StopChange => "Stop change",
		TransportApplicationType.RouteTransfer => "Route transfer",
		_ => "Transport request"
	};

	private static string RequestDirection(string? service, Guid? pickup, Guid? drop)
	{
		if (pickup.HasValue || drop.HasValue) return pickup.HasValue && drop.HasValue ? "Both" : pickup.HasValue ? "Pickup" : "Drop";
		var value = service?.Trim().ToLowerInvariant();
		return value != null && DropOnly.Contains(value) ? "Drop" : value != null && BothServices.Contains(value) ? "Both" : "Pickup";
	}

	private static DateOnly SchoolDate(DateTime value, TimeZoneInfo timeZone) =>
		DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(value.Kind == DateTimeKind.Unspecified
			? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime(), timeZone));
}
