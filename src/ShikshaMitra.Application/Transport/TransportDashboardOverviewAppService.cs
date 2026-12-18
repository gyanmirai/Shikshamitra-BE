using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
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
	IStudentRepository students,
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportRouteStop, Guid> routeStops,
	IRepository<TransportScheduledTrip, Guid> trips,
	IRepository<TransportAttendanceRun, Guid> runs,
	IRepository<TransportMember, Guid> members,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportApplication, Guid> requests,
	IRepository<TransportVehicle, Guid> vehicles,
	IRepository<TransportStaff, Guid> staff,
	IRepository<Employee, Guid> employees,
	IRepository<TransportVehicleCompliance, Guid> compliance,
	IRepository<TransportVehicleMaintenanceRecord, Guid> maintenance,
	IRepository<TransportStop, Guid> stops,
	IRepository<TransportZoneArea, Guid> zones,
	IRepository<AcademicCalendar, Guid> calendars,
	IRepository<AcademicCalendarDay, Guid> calendarDays) : ApplicationService, ITransportDashboardOverviewAppService
{
	public virtual async Task<TransportDashboardOverviewDto> GetOverviewAsync(Guid academicMediumId, Guid academicYearId)
	{
		if (CurrentTenant.Id is not { } tenantId || CurrentUser.Id is not { } userId)
			throw new AbpAuthorizationException();
		academicYearId = await scope.ResolveYearIdAsync(academicYearId, academicMediumId);
		var year = await scope.EnsureAsync(academicYearId, nameof(GetOverviewAsync));
		var now = DateTimeOffset.UtcNow;
		var today = await pricing.GetSchoolDateAsync(now.UtcDateTime);
		var firstDay = DateOnly.FromDateTime(year.StartDate);
		var lastDay = DateOnly.FromDateTime(year.EndDate);
		var inYear = today >= firstDay && today <= lastDay;
		var snapshotDate = today > lastDay ? lastDay : today < firstDay ? firstDay : today;
		var snapshot = snapshotDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var hasFullYearScope = await rosterAccess.CanAccessAsync(tenantId, userId, academicYearId);
		var attendanceAvailable = hasFullYearScope &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Transport.Attendance.View) &&
			(await rosterAccess.ResolveAsync(tenantId, userId, academicYearId)).IsOffice;

		var studentQuery = (await students.GetQueryableWithoutAutoIncludesAsync()).Where(student =>
			student.TenantId == tenantId && student.AcademicYearId == academicYearId);
		var scopedStudents = await studentScope.ApplyCurrentUserScopeAsync(studentQuery);
		var studentIds = await AsyncExecuter.ToListAsync(scopedStudents.Select(student => student.Id));
		var allowedStudents = studentIds.ToArray();
		var scopedEmployees = await staffAccess.GetScopedEmployeesAsync();
		var allowedEmployees = (await AsyncExecuter.ToListAsync(scopedEmployees.Select(employee => employee.Id))).ToArray();
		var activeMembers = (await members.GetListAsync(member => member.TenantId == tenantId && member.AcademicYearId == academicYearId &&
			member.Status == TransportMemberStatus.Active && (member.MemberType == TransportMemberType.Employee && member.EmployeeId.HasValue &&
			Enumerable.Contains(allowedEmployees, member.EmployeeId.Value) ||
			(member.StudentId.HasValue && Enumerable.Contains(allowedStudents, member.StudentId.Value))))).ToArray();
		var memberById = activeMembers.ToDictionary(member => member.Id);
		var memberIds = memberById.Keys.ToArray();
		var rows = await assignments.GetListAsync(assignment => assignment.TenantId == tenantId &&
			assignment.AcademicYearId == academicYearId && Enumerable.Contains(memberIds, assignment.MemberId) &&
			assignment.EffectiveFrom <= snapshot && (assignment.EffectiveTo == null || assignment.EffectiveTo > snapshot));
		var allocations = rows.OrderByDescending(row => row.EffectiveFrom).ThenBy(row => row.Id)
			.DistinctBy(row => row.MemberId).Select(row => TransportDashboardAnalytics.ToAllocation(memberById[row.MemberId], row)).ToArray();
		var pendingRequests = await requests.CountAsync(request => request.TenantId == tenantId &&
			request.AcademicYearId == academicYearId && request.Status == TransportApplicationStatus.Pending &&
			(request.MemberType == TransportMemberType.Employee && request.EmployeeId.HasValue && Enumerable.Contains(allowedEmployees, request.EmployeeId.Value) ||
			 (request.StudentId.HasValue && Enumerable.Contains(allowedStudents, request.StudentId.Value))));

		var allRoutes = await routes.GetListAsync(route => route.TenantId == tenantId && route.AcademicYearId == academicYearId);
		var activeRoutes = allRoutes.Where(route => route.Status == TransportRecordStatus.Active).ToArray();
		var routeById = activeRoutes.ToDictionary(route => route.Id);
		var routeIds = routeById.Keys.ToArray();
		var allTrips = (await trips.GetListAsync(trip => trip.TenantId == tenantId && trip.AcademicYearId == academicYearId &&
			Enumerable.Contains(routeIds, trip.RouteId) && trip.PublishedAt.HasValue && !trip.NeedsReview &&
			(trip.Direction == "Pickup" || trip.Direction == "Drop"))).ToArray();
		var routeDirections = allTrips.GroupBy(trip => trip.RouteId).ToDictionary(group => group.Key,
			group => group.Select(trip => trip.Direction).ToHashSet());
		foreach (var route in activeRoutes.Where(route => !routeDirections.ContainsKey(route.Id)))
		{
			var directions = TransportDashboardAnalytics.GetLegacyRouteDirections(route);
			if (directions.Count > 0)
				routeDirections.Add(route.Id, directions);
		}
		var vehicleRows = await vehicles.GetListAsync(vehicle => vehicle.TenantId == tenantId && vehicle.AcademicYearId == academicYearId);
		var vehicleById = vehicleRows.ToDictionary(vehicle => vehicle.Id);
		var staffRows = await staff.GetListAsync(profile => profile.TenantId == tenantId && profile.AcademicYearId == academicYearId);
		var staffEmployeeIds = staffRows.Select(profile => profile.EmployeeId).Distinct().ToArray();
		var employeeRows = await AsyncExecuter.ToListAsync(scopedEmployees.Where(employee => Enumerable.Contains(staffEmployeeIds, employee.Id)));
		var employeeById = employeeRows.ToDictionary(employee => employee.Id);
		var staffById = staffRows.ToDictionary(profile => profile.Id);
		var directory = await staffAccess.GetDirectoryCandidatesAsync();
		var directoryIds = await AsyncExecuter.ToListAsync(directory.Where(row => row.EmployeeId.HasValue).Select(row => row.EmployeeId!.Value));
		var staffCount = staffEmployeeIds.Where(employeeById.ContainsKey).Union(directoryIds).Count();
		var assignedDrivers = allTrips.Where(trip => trip.DriverStaffId.HasValue)
			.Select(trip => staffById.GetValueOrDefault(trip.DriverStaffId!.Value))
			.Where(profile => profile is { Status: TransportStaffStatus.Active, Role: TransportStaffRole.Driver }
				&& employeeById.ContainsKey(profile.EmployeeId)).Select(profile => profile!.EmployeeId).Distinct().Count();

		var operationRows = new List<TransportDashboardDailyOperationDto>();
		var todayTrips = inYear ? allTrips.Where(trip => trip.OperatingDays.Contains((int)today.DayOfWeek)).ToArray() : [];
		var allTripsById = allTrips.ToDictionary(trip => trip.Id);
		var dayRuns = attendanceAvailable && inYear
			? await runs.GetListAsync(run => run.TenantId == tenantId &&
				run.AcademicYearId == academicYearId && run.ServiceDate == today) : [];
		var recorded = dayRuns.Select(run => run.ScheduledTripId).ToHashSet();
		foreach (var run in dayRuns)
		{
			var trip = allTripsById.GetValueOrDefault(run.ScheduledTripId);
			var riders = run.GetRiders();
			operationRows.Add(new(run.ScheduledTripId, trip?.RouteId, run.RouteName, run.Direction,
				run.StartTime, run.EndTime, run.Vehicle, DriverName(trip), run.ClosedAt.HasValue ? "Completed" : "InProgress",
				riders.Count(rider => rider.BoardedAt == null && rider.DidNotRideReason == null), riders.Count(rider => rider.FlagReason != null),
				HasAssignmentGap(trip)));
		}
		foreach (var trip in todayTrips.Where(trip => !recorded.Contains(trip.Id)))
		{
			var vehicle = trip.VehicleId is { } vehicleId ? vehicleById.GetValueOrDefault(vehicleId) : null;
			operationRows.Add(new(trip.Id, trip.RouteId, routeById[trip.RouteId].RouteName, trip.Direction,
				trip.StartTime, trip.EndTime, vehicle?.RegistrationNo, DriverName(trip), attendanceAvailable ? "Scheduled" : null,
				attendanceAvailable ? 0 : null, attendanceAvailable ? 0 : null, HasAssignmentGap(trip)));
		}
		string? DriverName(TransportScheduledTrip? trip) =>
			TransportDashboardAnalytics.ResolveDriverName(trip?.DriverStaffId, staffById, employeeById);

		bool HasAssignmentGap(TransportScheduledTrip? trip) => trip?.VehicleId is not { } vehicleId || !vehicleById.TryGetValue(vehicleId, out var vehicle) ||
			vehicle.Status != TransportVehicleStatus.Active || trip.DriverStaffId is not { } driverId ||
			!staffById.TryGetValue(driverId, out var driver) || driver.Status != TransportStaffStatus.Active ||
			driver.Role != TransportStaffRole.Driver || !employeeById.ContainsKey(driver.EmployeeId);
		var gaps = operationRows.Count(row => row.HasAssignmentGap);
		var trendCounts = new List<TransportDashboardAnalytics.RunCount>();
		if (attendanceAvailable)
		{
			var runQuery = await runs.GetQueryableAsync();
			trendCounts = await AsyncExecuter.ToListAsync(runQuery.Where(run => run.TenantId == tenantId &&
				 run.AcademicYearId == academicYearId &&
				run.ServiceDate >= firstDay && run.ServiceDate <= lastDay && run.ServiceDate <= today)
				.GroupBy(run => run.ServiceDate).Select(group => new TransportDashboardAnalytics.RunCount(group.Key,
					group.Count(), group.Count(run => run.ClosedAt.HasValue))));
		}
		var attendance = attendanceAvailable ? TransportDashboardAnalytics.BuildAttendance(today, firstDay, lastDay, trendCounts)
			: new TransportDashboardAttendanceDto([], [], []);
		var stopRows = (await stops.GetListAsync(stop => stop.TenantId == tenantId && stop.AcademicYearId == academicYearId)).ToArray();
		var zoneRows = (await zones.GetListAsync(zone => zone.TenantId == tenantId && zone.AcademicYearId == academicYearId)).ToArray();
		var demand = TransportDashboardAnalytics.BuildDemand(allocations, stopRows, zoneRows, routeDirections);
		var farePending = await CountFarePendingAsync(academicYearId, snapshotDate, routeIds, stopRows, tenantId);
		var reminders = await GetRemindersAsync(academicYearId, tenantId, today, vehicleById, staffRows, employeeById);
		var holidayName = inYear ? await FindHolidayAsync(academicYearId, tenantId, today) : null;
		var studentCount = activeMembers.Where(member => member.StudentId.HasValue).Select(member => member.StudentId).Distinct().Count();
		var employeeCount = activeMembers.Where(member => member.EmployeeId.HasValue).Select(member => member.EmployeeId).Distinct().Count();
		return new(now, today, holidayName, attendanceAvailable,
			new(studentCount + employeeCount, studentCount, employeeCount, staffCount, assignedDrivers, vehicleRows.Count,
				vehicleRows.Count(vehicle => vehicle.Status == TransportVehicleStatus.Active),
				vehicleRows.Count(vehicle => vehicle.Status == TransportVehicleStatus.Maintenance), allRoutes.Count,
				allRoutes.Count(route => route.PublishedAt.HasValue), allRoutes.Count(route => route.IsPlanningDraft)),
			operationRows.OrderBy(row => row.StartTime).ThenBy(row => row.RouteName).ThenBy(row => row.Id).ToArray(),
			new(attendanceAvailable ? operationRows.Sum(row => row.FlaggedRiderCount ?? 0) : null,
				attendanceAvailable ? operationRows.Sum(row => row.UnmarkedStudentCount ?? 0) : null,
				gaps, (int)pendingRequests, reminders.Count(row => row.Type != "ServiceDue"), farePending),
			TransportDashboardAnalytics.BuildCapacity(activeRoutes, allTrips, allocations, hasFullYearScope), attendance, demand.Stops, demand.Zones,
			reminders.OrderBy(row => row.DueDate).ThenBy(row => row.EntityName).ToArray());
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

	private async Task<List<TransportDashboardReminderDto>> GetRemindersAsync(Guid yearId, Guid tenantId, DateOnly today,
		IReadOnlyDictionary<Guid, TransportVehicle> vehicleById, List<TransportStaff> staffRows,
		IReadOnlyDictionary<Guid, Employee> employeeById)
	{
		var result = new List<TransportDashboardReminderDto>();
		var threshold = today.AddDays(30);
		var activeVehicleIds = vehicleById.Values.Where(vehicle => vehicle.Status == TransportVehicleStatus.Active ||
			vehicle.Status == TransportVehicleStatus.Maintenance).Select(vehicle => vehicle.Id).ToArray();
		var serviceRows = await maintenance.GetListAsync(row => row.TenantId == tenantId && row.AcademicYearId == yearId &&
			Enumerable.Contains(activeVehicleIds, row.VehicleId));
		foreach (var row in serviceRows.OrderByDescending(row => row.ServiceDate).ThenByDescending(row => row.CreationTime).DistinctBy(row => row.VehicleId))
			Add("ServiceDue", row.VehicleId, vehicleById[row.VehicleId].RegistrationNo, row.NextServiceDate, "Service due");
		var complianceRows = await compliance.GetListAsync(row => row.TenantId == tenantId && row.AcademicYearId == yearId &&
			Enumerable.Contains(activeVehicleIds, row.VehicleId));
		foreach (var row in complianceRows)
		{
			var name = vehicleById[row.VehicleId].RegistrationNo;
			Add("DocumentExpiry", row.VehicleId, name, row.InsuranceExpiryDate, "Insurance expiry");
			Add("DocumentExpiry", row.VehicleId, name, row.PucExpiryDate, "PUC expiry");
			Add("DocumentExpiry", row.VehicleId, name, row.FitnessExpiryDate, "Fitness expiry");
		}
		foreach (var profile in staffRows.Where(profile => profile.Status == TransportStaffStatus.Active && profile.Role == TransportStaffRole.Driver))
		{
			if (employeeById.TryGetValue(profile.EmployeeId, out var employee))
				Add("LicenceExpiry", profile.Id, employee.EmployeeName, profile.LicenseExpiryDate, "Licence expiry");
		}
		return result;

		void Add(string type, Guid id, string name, DateTime? value, string description)
		{
			if (value is { } expiry && DateOnly.FromDateTime(expiry) <= threshold)
				result.Add(new($"{type}:{id}:{description}", type, id, name, DateOnly.FromDateTime(expiry), description));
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
