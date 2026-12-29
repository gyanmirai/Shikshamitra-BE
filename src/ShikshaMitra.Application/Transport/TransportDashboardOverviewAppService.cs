using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
[Authorize(ShikshaMitraSubModulePermissions.TransportDashboard)]
public class TransportDashboardOverviewAppService(
	TransportAcademicScope scope,
	TransportPricingModelReader pricing,
	TransportRouteStopPricingReader stopPricing,
	TransportAttendanceRosterAccess rosterAccess,
	TransportStaffEnrollmentAccess staffAccess,
	StudentScopeAccessService studentScope,
	StudentRecordsEnrollmentScopeService enrollmentScope,
	TransportDashboardSeatReader seatReader,
	TransportDashboardRecentActivityReader activityReader,
	NotificationSchoolTimeZone schoolTimeZone,
	IStudentRepository students,
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportRouteStop, Guid> routeStops,
	IRepository<TransportScheduledTrip, Guid> trips,
	IRepository<TransportAttendanceRun, Guid> runs,
	IRepository<TransportMember, Guid> members,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportApplication, Guid> requests,
	IRepository<TransportVehicle, Guid> vehicles,
	IRepository<TransportVehicleType, Guid> vehicleTypes,
	IRepository<TransportStaff, Guid> staff,
	IRepository<Employee, Guid> employees,
	IRepository<TransportVehicleCompliance, Guid> compliance,
	IRepository<TransportVehicleMaintenanceRecord, Guid> maintenance,
	IRepository<TransportStop, Guid> stops,
	IRepository<TransportZoneArea, Guid> zones,
	IRepository<AcademicCalendar, Guid> calendars,
	IRepository<AcademicCalendarDay, Guid> calendarDays) : ApplicationService, ITransportDashboardOverviewAppService
{
	private enum DashboardView { Overview, Today, Analytics }

	private sealed record EmployeeName(Guid Id, string Code, string? FirstName, string? LastName)
	{
		public string Name => string.Join(" ", new[] { FirstName, LastName }.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));
		public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Code : Name;
	}

	public virtual Task<TransportDashboardOverviewDto> GetOverviewAsync(Guid academicMediumId, Guid academicYearId) =>
		ReadAsync(academicMediumId, academicYearId, DashboardView.Overview, null, null, null, null, null);

	public virtual Task<TransportDashboardOverviewDto> GetTodayAsync(Guid academicYearId, DateOnly? date, Guid? routeId, string? direction) =>
		ReadAsync(Guid.Empty, academicYearId, DashboardView.Today, date, null, null, routeId, direction);

	public virtual Task<TransportDashboardOverviewDto> GetAnalyticsAsync(Guid academicYearId, DateOnly? from, DateOnly? to,
		Guid? routeId, string? direction) => ReadAsync(Guid.Empty, academicYearId, DashboardView.Analytics, null, from, to, routeId, direction);

	private async Task<TransportDashboardOverviewDto> ReadAsync(Guid academicMediumId, Guid academicYearId, DashboardView view,
		DateOnly? selectedDate, DateOnly? selectedFrom, DateOnly? selectedTo, Guid? routeId, string? selectedDirection)
	{
		if (CurrentTenant.Id is not { } tenantId || CurrentUser.Id is not { } userId)
			throw new AbpAuthorizationException();
		academicYearId = await scope.ResolveYearIdAsync(academicYearId, academicMediumId);
		var year = await scope.EnsureAsync(academicYearId, nameof(GetOverviewAsync));
		var now = DateTimeOffset.UtcNow;
		var zone = await schoolTimeZone.GetAsync();
		var schoolToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now.UtcDateTime, zone));
		var firstDay = DateOnly.FromDateTime(year.StartDate);
		var lastDay = DateOnly.FromDateTime(year.EndDate);
		var defaultDate = schoolToday > lastDay ? lastDay : schoolToday < firstDay ? firstDay : schoolToday;
		var today = view == DashboardView.Overview ? schoolToday : selectedDate ?? defaultDate;
		var inYear = today >= firstDay && today <= lastDay;
		var snapshotDate = view == DashboardView.Today ? today : defaultDate;
		var to = selectedTo ?? defaultDate;
		var from = selectedFrom ?? (to.DayNumber - firstDay.DayNumber > 29 ? to.AddDays(-29) : firstDay);
		var direction = selectedDirection ?? "Both";
		if (direction is not ("Pickup" or "Drop" or "Both"))
			throw new BusinessException(TransportErrorCodes.ReportRequestInvalid).WithData("Field", "direction");
		if ((view == DashboardView.Today && !inYear) || (view == DashboardView.Analytics &&
			(from < firstDay || to > lastDay || from > to)))
			throw new BusinessException(TransportErrorCodes.ReportRequestInvalid).WithData("Field", view == DashboardView.Today ? "date" : "dateRange");
		var includeOperations = view != DashboardView.Analytics;
		var includeAnalytics = view != DashboardView.Today;
		var isLegacy = view == DashboardView.Overview;
		var snapshot = snapshotDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var hasFullYearScope = await rosterAccess.CanAccessAsync(tenantId, userId, academicYearId);
		var attendanceAvailable = hasFullYearScope &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Transport.Attendance.View) &&
			(await rosterAccess.ResolveAsync(tenantId, userId, academicYearId)).IsOffice;
		var canViewRequests = isLegacy || await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.View);
		var canViewVehicles = isLegacy || await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Transport.VehicleManagement.View);
		var canViewStaff = isLegacy || await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Transport.TransportStaffManagement.View);

		var allYearStudents = !isLegacy && await studentScope.CurrentUserHasAcademicYearWideScopeAsync(academicYearId);
		var allowedStudents = allYearStudents ? Array.Empty<Guid>() : await ReadVisibleStudentIdsAsync(tenantId, academicYearId, isLegacy);
		var scopedEmployees = await staffAccess.GetScopedEmployeesAsync();
		var allowedEmployees = (await AsyncExecuter.ToListAsync(scopedEmployees.Select(employee => employee.Id))).ToArray();
		var visibleMembers = (await members.GetListAsync(member => member.TenantId == tenantId && member.AcademicYearId == academicYearId &&
			(!isLegacy || member.Status == TransportMemberStatus.Active) && (member.MemberType == TransportMemberType.Employee && member.EmployeeId.HasValue &&
			Enumerable.Contains(allowedEmployees, member.EmployeeId.Value) ||
			(member.StudentId.HasValue && (allYearStudents || Enumerable.Contains(allowedStudents, member.StudentId.Value)))))).ToArray();
		var memberById = visibleMembers.ToDictionary(member => member.Id);
		var memberIds = memberById.Keys.ToArray();
		var historyFrom = view == DashboardView.Analytics && from < snapshotDate ? from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) : snapshot;
		var historyTo = view == DashboardView.Analytics && to > snapshotDate ? to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) : snapshot;
		var rows = await assignments.GetListAsync(assignment => assignment.TenantId == tenantId &&
			assignment.AcademicYearId == academicYearId && Enumerable.Contains(memberIds, assignment.MemberId) &&
			assignment.EffectiveFrom <= historyTo && (assignment.EffectiveTo == null || assignment.EffectiveTo > historyFrom));
		// Phase 2 reads its task summary separately. Keep these aggregate fields only for the legacy overview contract.
		var pendingRequests = isLegacy ? await requests.CountAsync(request => request.TenantId == tenantId &&
			request.AcademicYearId == academicYearId && request.Status == TransportApplicationStatus.Pending &&
			(request.MemberType == TransportMemberType.Employee && request.EmployeeId.HasValue && Enumerable.Contains(allowedEmployees, request.EmployeeId.Value) ||
			 (request.StudentId.HasValue && Enumerable.Contains(allowedStudents, request.StudentId.Value)))) : 0;

		var allRoutes = await routes.GetListAsync(route => route.TenantId == tenantId && route.AcademicYearId == academicYearId);
		if (routeId.HasValue && allRoutes.All(route => route.Id != routeId))
			throw new BusinessException(TransportErrorCodes.RouteNotFound);
		var selectedRoutes = allRoutes.Where(route => !routeId.HasValue || route.Id == routeId).ToArray();
		var selectedRouteIds = selectedRoutes.Select(route => route.Id).ToArray();
		var knownTrips = await trips.GetListAsync(trip => trip.TenantId == tenantId && trip.AcademicYearId == academicYearId &&
			Enumerable.Contains(selectedRouteIds, trip.RouteId));
		var knownTripIds = knownTrips.Select(trip => trip.Id).ToArray();
		var knownTripsById = knownTrips.ToDictionary(trip => trip.Id);
		var configuredTrips = knownTrips.Where(trip => trip.PublishedAt.HasValue && !trip.NeedsReview &&
			(trip.Direction == "Pickup" || trip.Direction == "Drop")).ToArray();
		var configuredDirections = configuredTrips.GroupBy(trip => trip.RouteId).ToDictionary(group => group.Key,
			group => group.Select(trip => trip.Direction).ToHashSet());
		foreach (var route in selectedRoutes.Where(route => !configuredDirections.ContainsKey(route.Id)))
		{
			var directions = TransportDashboardAnalytics.GetLegacyRouteDirections(route);
			if (directions.Count > 0) configuredDirections.Add(route.Id, directions);
		}
		var routesMatchingDirection = selectedRoutes.Where(route => direction == "Both" ||
			configuredDirections.GetValueOrDefault(route.Id)?.Contains(direction) == true).ToArray();
		var activeRoutes = routesMatchingDirection.Where(route => route.Status == TransportRecordStatus.Active &&
			(isLegacy || !route.IsPlanningDraft)).ToArray();
		var routeById = activeRoutes.ToDictionary(route => route.Id);
		var routeIds = routeById.Keys.ToArray();
		var allTrips = configuredTrips.Where(trip => routeById.ContainsKey(trip.RouteId) && (direction == "Both" || trip.Direction == direction)).ToArray();
		if (isLegacy) knownTripsById = allTrips.ToDictionary(trip => trip.Id);
		var routeDirections = configuredDirections.Where(row => routeById.ContainsKey(row.Key)).ToDictionary(row => row.Key, row => row.Value);
		var allocations = TransportDashboardAnalytics.EffectiveAssignments(rows, snapshot)
			.Select(row => TransportDashboardAnalytics.ToAllocation(memberById[row.MemberId], row))
			.Where(row => (!routeId.HasValue || row.RouteId == routeId) && TransportDashboardAnalytics.MatchesDirection(row, direction) &&
				(direction == "Both" || configuredDirections.GetValueOrDefault(row.RouteId)?.Contains(direction) == true))
			.Select(row => TransportDashboardAnalytics.SelectDirection(row, direction)).ToArray();
		var filteredSetup = routeId.HasValue || direction != "Both";
		var assignedVehicleIds = allTrips.Select(trip => trip.VehicleId).OfType<Guid>().ToArray();
		var vehicleRows = await vehicles.GetListAsync(vehicle => vehicle.TenantId == tenantId && vehicle.AcademicYearId == academicYearId &&
			(!filteredSetup || Enumerable.Contains(assignedVehicleIds, vehicle.Id)));
		var vehicleById = vehicleRows.ToDictionary(vehicle => vehicle.Id);
		var assignedStaffIds = allTrips.SelectMany(trip => new[] { trip.DriverStaffId, trip.AttendantStaffId }).OfType<Guid>().Distinct().ToArray();
		var staffRows = await staff.GetListAsync(profile => profile.TenantId == tenantId && profile.AcademicYearId == academicYearId &&
			(!filteredSetup || Enumerable.Contains(assignedStaffIds, profile.Id)));
		var staffEmployeeIds = staffRows.Select(profile => profile.EmployeeId).Distinct().ToArray();
		var employeeRows = await AsyncExecuter.ToListAsync(scopedEmployees.Where(employee => Enumerable.Contains(staffEmployeeIds, employee.Id))
			.Select(employee => new EmployeeName(employee.Id, employee.EmployeeCode, employee.FirstName, employee.LastName)));
		var employeeById = employeeRows.ToDictionary(employee => employee.Id);
		var staffById = staffRows.ToDictionary(profile => profile.Id);
		// Assignment readiness does not depend on authority to read the assigned employee's HR details.
		var activeDriverEmployeeIds = isLegacy ? employeeById.Keys.ToHashSet() : (await AsyncExecuter.ToListAsync(
			(await employees.GetQueryableAsync()).Where(employee => employee.TenantId == tenantId &&
				Enumerable.Contains(staffEmployeeIds, employee.Id) &&
				(employee.EmployeeStatusType == null || employee.EmployeeStatusType == EmployeeStatusType.Active))
				.Select(employee => employee.Id))).ToHashSet();
		var directory = filteredSetup ? [] : await AsyncExecuter.ToListAsync(await staffAccess.GetDirectoryCandidatesAsync());
		var staffRoles = staffRows.Where(profile => employeeById.ContainsKey(profile.EmployeeId))
			.Select(profile => (profile.EmployeeId, profile.Role)).Concat(directory.Where(candidate => candidate.EmployeeId.HasValue)
			.Select(candidate => (EmployeeId: candidate.EmployeeId!.Value, candidate.Role))).ToArray();
		var staffCount = staffRoles.Select(row => row.EmployeeId).Distinct().Count();
		var assignedDrivers = allTrips.Where(trip => trip.DriverStaffId.HasValue)
			.Select(trip => staffById.GetValueOrDefault(trip.DriverStaffId!.Value))
			.Where(profile => profile is { Status: TransportStaffStatus.Active, Role: TransportStaffRole.Driver }
				&& activeDriverEmployeeIds.Contains(profile.EmployeeId) && employeeById.ContainsKey(profile.EmployeeId))
			.Select(profile => profile!.EmployeeId).Distinct().Count();

		var operationRows = new List<TransportDashboardDailyOperationDto>();
		var dayEnd = TimeZoneInfo.ConvertTimeToUtc(today.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
		var todayTrips = includeOperations && inYear ? allTrips.Where(trip => trip.OperatingDays.Contains((int)today.DayOfWeek) &&
			(isLegacy || trip.PublishedAt < dayEnd && (!trip.LastModificationTime.HasValue || trip.LastModificationTime < dayEnd))).ToArray() : [];
		var dayRuns = includeOperations && attendanceAvailable && inYear
			? await runs.GetListAsync(run => run.TenantId == tenantId &&
				run.AcademicYearId == academicYearId && run.ServiceDate == today &&
				(!routeId.HasValue || Enumerable.Contains(knownTripIds, run.ScheduledTripId)) &&
				(direction == "Both" || run.Direction == direction)) : [];
		var recorded = dayRuns.Select(run => run.ScheduledTripId).ToHashSet();
		foreach (var run in dayRuns)
		{
			var trip = knownTripsById.GetValueOrDefault(run.ScheduledTripId);
			var riders = run.GetRiders();
			operationRows.Add(new(run.ScheduledTripId, trip?.RouteId, run.RouteName, run.Direction,
				run.StartTime, run.EndTime, canViewVehicles ? run.Vehicle : null, DriverName(trip), run.ClosedAt.HasValue ? "Completed" : "InProgress",
				riders.Count(rider => rider.BoardedAt == null && rider.DidNotRideReason == null &&
					(isLegacy || memberById.GetValueOrDefault(rider.MemberId)?.StudentId != null)),
				HasAssignmentGap(trip))
			{
				DriverAssigned = isLegacy ? null : trip?.DriverStaffId.HasValue,
				VehicleAssigned = isLegacy ? null : !string.IsNullOrWhiteSpace(run.Vehicle) ? true : trip?.VehicleId.HasValue
			});
		}
		foreach (var trip in todayTrips.Where(trip => !recorded.Contains(trip.Id)))
		{
			var vehicle = trip.VehicleId is { } vehicleId ? vehicleById.GetValueOrDefault(vehicleId) : null;
			operationRows.Add(new(trip.Id, trip.RouteId, routeById[trip.RouteId].RouteName, trip.Direction,
				trip.StartTime, trip.EndTime, canViewVehicles ? vehicle?.RegistrationNo : null, DriverName(trip), attendanceAvailable ? "Scheduled" : null,
				attendanceAvailable ? 0 : null, HasAssignmentGap(trip))
			{
				DriverAssigned = isLegacy ? null : trip.DriverStaffId.HasValue,
				VehicleAssigned = isLegacy ? null : trip.VehicleId.HasValue
			});
		}
		string? DriverName(TransportScheduledTrip? trip) => canViewStaff && trip?.DriverStaffId is { } staffId &&
			staffById.TryGetValue(staffId, out var profile) ? employeeById.GetValueOrDefault(profile.EmployeeId)?.DisplayName : null;

		bool HasAssignmentGap(TransportScheduledTrip? trip) => trip?.VehicleId is not { } vehicleId || !vehicleById.TryGetValue(vehicleId, out var vehicle) ||
			vehicle.Status != TransportVehicleStatus.Active || trip.DriverStaffId is not { } driverId ||
			!staffById.TryGetValue(driverId, out var driver) || driver.Status != TransportStaffStatus.Active ||
			driver.Role != TransportStaffRole.Driver || !activeDriverEmployeeIds.Contains(driver.EmployeeId);
		var trendCounts = new List<TransportDashboardAnalytics.RunCount>();
		if (includeAnalytics && attendanceAvailable)
		{
			var runQuery = await runs.GetQueryableAsync();
			var trendStart = isLegacy ? firstDay : from;
			var trendEnd = isLegacy ? schoolToday : to < schoolToday ? to : schoolToday;
			trendCounts = await AsyncExecuter.ToListAsync(runQuery.Where(run => run.TenantId == tenantId &&
				 run.AcademicYearId == academicYearId &&
				run.ServiceDate >= trendStart && run.ServiceDate <= lastDay && run.ServiceDate <= trendEnd &&
				(!routeId.HasValue || Enumerable.Contains(knownTripIds, run.ScheduledTripId)) &&
				(direction == "Both" || run.Direction == direction))
				.GroupBy(run => run.ServiceDate).Select(group => new TransportDashboardAnalytics.RunCount(group.Key,
					group.Count(), group.Count(run => run.ClosedAt.HasValue))));
		}
		var attendance = !includeAnalytics || !attendanceAvailable ? new TransportDashboardAttendanceDto([], [], []) : isLegacy
			? TransportDashboardAnalytics.BuildAttendance(schoolToday, firstDay, lastDay, trendCounts)
			: TransportDashboardAnalytics.BuildAttendanceRange(from, to, schoolToday, trendCounts);
		var stopRows = includeAnalytics ? (await stops.GetListAsync(stop => stop.TenantId == tenantId && stop.AcademicYearId == academicYearId)).ToArray() : [];
		var zoneRows = includeAnalytics ? (await zones.GetListAsync(zone => zone.TenantId == tenantId && zone.AcademicYearId == academicYearId)).ToArray() : [];
		var demandAllocations = isLegacy ? allocations : allocations.Where(row => routeById.ContainsKey(row.RouteId)).ToArray();
		var demand = includeAnalytics ? TransportDashboardAnalytics.BuildDemand(demandAllocations, stopRows, zoneRows, routeDirections) :
			(Array.Empty<TransportDashboardStopDemandDto>(), new TransportDashboardZoneDemandDto([], [], []));
		var farePending = isLegacy ? await CountFarePendingAsync(academicYearId, snapshotDate, routeIds, stopRows, tenantId) : 0;
		var reminders = includeOperations ? await GetRemindersAsync(academicYearId, tenantId, today, vehicleById, staffRows, employeeById,
			canViewVehicles, canViewStaff, isLegacy) : [];
		var holidayName = includeOperations && inYear ? await FindHolidayAsync(academicYearId, tenantId, today) : null;
		var activeMembers = isLegacy ? visibleMembers : allocations.Select(row => memberById[row.MemberId]).ToArray();
		var studentCount = activeMembers.Where(member => member.StudentId.HasValue).Select(member => member.StudentId).Distinct().Count();
		var employeeCount = activeMembers.Where(member => member.EmployeeId.HasValue).Select(member => member.EmployeeId).Distinct().Count();
		var totals = new TransportDashboardTotalsDto(studentCount + employeeCount, studentCount, employeeCount, staffCount, assignedDrivers, vehicleRows.Count,
				vehicleRows.Count(vehicle => vehicle.Status == TransportVehicleStatus.Active),
				vehicleRows.Count(vehicle => vehicle.Status == TransportVehicleStatus.Maintenance), routesMatchingDirection.Length,
				routesMatchingDirection.Count(route => route.PublishedAt.HasValue), routesMatchingDirection.Count(route => route.IsPlanningDraft))
		{
			Drivers = isLegacy ? null : staffRoles.Where(row => row.Role == TransportStaffRole.Driver).Select(row => row.EmployeeId).Distinct().Count(),
			Attendants = isLegacy ? null : staffRoles.Where(row => row.Role == TransportStaffRole.Conductor).Select(row => row.EmployeeId).Distinct().Count()
		};
		var capacity = includeAnalytics ? TransportDashboardAnalytics.BuildCapacity(activeRoutes, allTrips, allocations, hasFullYearScope) : [];
		if (direction != "Both")
			capacity = capacity.Select(row => direction == "Pickup" ? row with { DropOccupiedSeats = null, DropUsagePercent = null } :
				row with { PickupOccupiedSeats = null, PickupUsagePercent = null }).ToArray();
		var response = new TransportDashboardOverviewDto(now, today, holidayName, attendanceAvailable, totals,
			operationRows.OrderBy(row => row.StartTime).ThenBy(row => row.RouteName).ThenBy(row => row.Id).ToArray(),
			isLegacy ? new TransportDashboardAttentionDto(attendanceAvailable ? operationRows.Sum(row => row.UnmarkedStudentCount ?? 0) : null,
				operationRows.Count(row => row.HasAssignmentGap), (int)pendingRequests, reminders.Count(row => row.Type != "ServiceDue"), farePending) : null,
			capacity, attendance, demand.Item1, demand.Item2,
			reminders.OrderBy(row => row.DueDate).ThenBy(row => row.EntityName).ToArray());
		if (isLegacy) return response;

		var routeOptions = allRoutes.OrderBy(route => route.RouteName).ThenBy(route => route.Id)
			.Select(route => new TransportDashboardRouteOptionDto(route.Id, route.RouteName)).ToArray();
		if (view == DashboardView.Today)
			return response with
			{
				RouteOptions = routeOptions,
				SnapshotDate = snapshotDate,
				RecentActivity = await activityReader.ReadAsync(tenantId, academicYearId, today, routeId, direction,
					allowedStudents, allowedEmployees, allYearStudents, memberById, vehicleRows, dayRuns, knownTripsById, canViewRequests, canViewVehicles, zone)
			};

		var seatState = canViewRequests && schoolToday >= firstDay
			? await seatReader.ReadAsync(tenantId, academicYearId, snapshotDate, routeId, direction) : null;
		var intervals = rows.Select(row =>
		{
			var member = memberById[row.MemberId];
			var allocation = TransportDashboardAnalytics.ToAllocation(member, row);
			if (row.PickupStopId == null && row.DropStopId == null && configuredDirections.TryGetValue(row.RouteId, out var supported))
			{
				// Legacy assignments store a single stop. Use the configured direction instead of assuming both services.
				if (!supported.Contains("Pickup")) allocation = allocation with { PickupStopId = null };
				if (!supported.Contains("Drop")) allocation = allocation with { DropStopId = null };
			}
			return new TransportDashboardAnalytics.MembershipInterval(member.Id, member.MemberType, member.SourceId, row.RouteId,
				allocation.PickupStopId, allocation.DropStopId, row.EffectiveFrom, row.EffectiveTo, row.Id);
		}).ToArray();
		return response with
		{
			RouteOptions = routeOptions,
			From = from,
			To = to,
			SnapshotDate = snapshotDate,
			SeatAllocation = seatState == null ? null : new(seatState.Required, seatState.Assigned, seatState.Unassigned),
			VehicleAvailability = canViewVehicles ? await BuildVehicleAvailabilityAsync(tenantId, academicYearId, vehicleRows) : null,
			MembershipGrowth = TransportDashboardAnalytics.BuildMembershipGrowth(from, to, schoolToday, intervals, routeId, direction)
		};
	}

	private async Task<Guid[]> ReadVisibleStudentIdsAsync(Guid tenantId, Guid academicYearId, bool isLegacy)
	{
		var query = (await students.GetQueryableWithoutAutoIncludesAsync()).Where(student =>
			student.TenantId == tenantId && student.AcademicYearId == academicYearId);
		var scoped = (await studentScope.ApplyCurrentUserScopeAsync(query)).Select(student => student.Id);
		if (!isLegacy)
		{
			// A student's current placement may have moved after the service year. Only authorized historical enrollments are added.
			var enrollments = await enrollmentScope.GetQueryableAsync();
			scoped = scoped.Union(enrollments.Where(enrollment => enrollment.TenantId == tenantId &&
				enrollment.AcademicYearId == academicYearId).Select(enrollment => enrollment.StudentId));
		}
		return (await AsyncExecuter.ToListAsync(scoped)).ToArray();
	}

	private async Task<int> CountFarePendingAsync(Guid yearId, DateOnly date, Guid[] routeIds, TransportStop[] stopRows, Guid tenantId)
	{
		if (routeIds.Length == 0)
			return 0;
		var model = await pricing.ResolveAsync(yearId, date);
		if (model == null)
			return routeIds.Length;
		if (model.Model == nameof(TransportPricingModelType.SchoolFixed))
			return model.Amount.HasValue ? 0 : routeIds.Length;
		var activeStopIds = stopRows.Where(stop => stop.Status == TransportRecordStatus.Active).Select(stop => stop.Id).ToArray();
		var links = await routeStops.GetListAsync(link => link.TenantId == tenantId &&
			Enumerable.Contains(routeIds, link.RouteId) && Enumerable.Contains(activeStopIds, link.StopId));
		if (model.Model == nameof(TransportPricingModelType.DistanceBased))
		{
			if (model.RatePerKm is not > 0)
				return routeIds.Length;
			var distances = await stopPricing.GetDistancesForRoutesAsync(yearId, routeIds, activeStopIds);
			return links.Where(link => !distances.ContainsKey((link.RouteId, link.StopId))).Select(link => link.RouteId).Distinct().Count();
		}
		var prices = await stopPricing.GetPricesForRoutesAsync(yearId, routeIds, activeStopIds, date);
		return links.Where(link => !prices.TryGetValue((link.RouteId, link.StopId), out var price) || price.Amount == null)
			.Select(link => link.RouteId).Distinct().Count();
	}

	private async Task<TransportDashboardVehicleAvailabilityDto[]> BuildVehicleAvailabilityAsync(Guid tenantId, Guid yearId,
		IReadOnlyCollection<TransportVehicle> vehicleRows)
	{
		var ids = vehicleRows.Select(vehicle => vehicle.VehicleTypeId).Distinct().ToArray();
		var query = await vehicleTypes.GetQueryableAsync();
		var types = (await AsyncExecuter.ToListAsync(query.Where(type => type.TenantId == tenantId &&
			type.AcademicYearId == yearId && Enumerable.Contains(ids, type.Id)).Select(type => new { type.Id, type.Name })))
			.ToDictionary(type => type.Id, type => type.Name);
		return vehicleRows.Where(vehicle => vehicle.Status == TransportVehicleStatus.Active || vehicle.Status == TransportVehicleStatus.Maintenance)
			.GroupBy(vehicle => types.GetValueOrDefault(vehicle.VehicleTypeId) ?? "Unknown type")
			.Select(group => new TransportDashboardVehicleAvailabilityDto(group.Key,
				group.Count(vehicle => vehicle.Status == TransportVehicleStatus.Active),
				group.Count(vehicle => vehicle.Status == TransportVehicleStatus.Maintenance)))
			.OrderByDescending(group => group.Active + group.Maintenance).ThenBy(group => group.VehicleType).ToArray();
	}

	private async Task<List<TransportDashboardReminderDto>> GetRemindersAsync(Guid yearId, Guid tenantId, DateOnly today,
		IReadOnlyDictionary<Guid, TransportVehicle> vehicleById, List<TransportStaff> staffRows,
		IReadOnlyDictionary<Guid, EmployeeName> employeeById, bool canViewVehicles, bool canViewStaff, bool isLegacy)
	{
		var result = new List<TransportDashboardReminderDto>();
		var threshold = today.AddDays(30);
		var activeVehicleIds = vehicleById.Values.Where(vehicle => vehicle.Status == TransportVehicleStatus.Active ||
			vehicle.Status == TransportVehicleStatus.Maintenance).Select(vehicle => vehicle.Id).ToArray();
		if (canViewVehicles && activeVehicleIds.Length > 0)
		{
			var serviceRows = await maintenance.GetListAsync(row => row.TenantId == tenantId && row.AcademicYearId == yearId &&
				Enumerable.Contains(activeVehicleIds, row.VehicleId));
			foreach (var row in serviceRows.OrderByDescending(row => row.ServiceDate).ThenByDescending(row => row.CreationTime).ThenBy(row => row.Id)
				.DistinctBy(row => (row.VehicleId, ServiceType: isLegacy ? "" : row.ServiceType)))
				Add("ServiceDue", row.VehicleId, vehicleById[row.VehicleId].RegistrationNo, row.NextServiceDate,
					isLegacy ? "Service due" : $"{row.ServiceType} service due");
			var complianceRows = await compliance.GetListAsync(row => row.TenantId == tenantId && row.AcademicYearId == yearId &&
				Enumerable.Contains(activeVehicleIds, row.VehicleId));
			foreach (var row in complianceRows)
			{
				var name = vehicleById[row.VehicleId].RegistrationNo;
				Add("DocumentExpiry", row.VehicleId, name, row.InsuranceExpiryDate, "Insurance expiry");
				Add("DocumentExpiry", row.VehicleId, name, row.PucExpiryDate, "PUC expiry");
				Add("DocumentExpiry", row.VehicleId, name, row.FitnessExpiryDate, "Fitness expiry");
			}
		}
		foreach (var profile in staffRows.Where(profile => canViewStaff && profile.Status == TransportStaffStatus.Active && profile.Role == TransportStaffRole.Driver))
		{
			if (employeeById.TryGetValue(profile.EmployeeId, out var employee))
				Add("LicenceExpiry", profile.Id, employee.DisplayName, profile.LicenseExpiryDate, "Licence expiry");
		}
		return result;

		void Add(string type, Guid id, string name, DateTime? value, string description)
		{
			if (value is not { } expiry) return;
			var dueDate = DateOnly.FromDateTime(expiry);
			if (dueDate <= threshold && (isLegacy || dueDate >= today))
				result.Add(new($"{type}:{id}:{description}", type, id, name, dueDate, description));
		}
	}

	private async Task<string?> FindHolidayAsync(Guid yearId, Guid tenantId, DateOnly today)
	{
		var date = today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var calendarQuery = await calendars.GetQueryableAsync();
		var dayQuery = await calendarDays.GetQueryableAsync();
		var holidays = await AsyncExecuter.ToListAsync(from calendar in calendarQuery
			join day in dayQuery on calendar.Id equals day.AcademicCalendarId
			where calendar.TenantId == tenantId && day.TenantId == tenantId &&
				calendar.AcademicYearId == yearId && calendar.Status == CalendarStatus.Published && day.Date == date &&
				day.Status == CalendarDayStatus.Active && day.AppliesToAll &&
				(day.DayType == DayType.Holiday || day.DayType == DayType.Vacation || day.DayType == DayType.EmergencyClosure)
			select new { calendar.AcademicMediumId, day.Title });
		var mediumIds = await scope.GetMediumIdsAsync(yearId);
		if (mediumIds.Length == 0 || !mediumIds.All(id => holidays.Any(day => day.AcademicMediumId == id))) return null;
		return string.Join(", ", holidays.Select(day => day.Title).Distinct().OrderBy(name => name));
	}
}
