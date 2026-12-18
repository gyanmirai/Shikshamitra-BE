using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
public partial class TransportOperationalReportReader(
	IStudentRepository students, StudentScopeAccessService studentScope,
	TransportRequestStudentIdentityReader identities, NotificationSchoolTimeZone schoolTimeZone,
	TransportStaffDocumentPolicy staffDocumentPolicy) : ApplicationService, ITransientDependency
{
	public async Task<TransportReportPreviewDto> ReadAsync(TransportReportRequestDto input, bool all = false)
	{
		var year = await Repository<AcademicYear>().GetAsync(input.AcademicYearId);
		var timeZone = await schoolTimeZone.GetAsync();
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, timeZone));
		var start = DateOnly.FromDateTime(year.StartDate);
		var end = DateOnly.FromDateTime(year.EndDate);
		var currentDay = today < start ? start : today > end ? end : today;
		var period = new ReportPeriod(input.AsOf ?? currentDay, input.From ?? start, input.To ?? end, today, timeZone);
		return input.ReportType switch
		{
			"RouteRegister" or "RouteSheet" or "RouteCapacity" or "RouteReadiness" or "StopDistribution" or "ZoneDemand" =>
				await ReadRoutesAsync(input, period),
			"StudentAllocation" or "RequestRegister" or "ClassTransportSummary" => await ReadStudentsAsync(input, period),
			"DailyAttendance" or "AttendanceExceptions" or "DailyRouteOperations" => await ReadAttendanceAsync(input, period),
			"VehicleRegister" or "VehicleDocuments" or "VehicleMaintenance" or "VehicleAvailability" => await ReadVehiclesAsync(input, period),
			"StaffRegister" or "StaffDocuments" => await ReadStaffAsync(input, period),
			"MonthlySummary" => await ReadMonthlyAsync(input, period),
			_ => throw new BusinessException(TransportErrorCodes.ReportRequestInvalid)
		};
	}

	private IRepository<TEntity, Guid> Repository<TEntity>() where TEntity : class, IEntity<Guid> =>
		LazyServiceProvider.LazyGetRequiredService<IRepository<TEntity, Guid>>();

	private Task<List<TEntity>> LoadAsync<TEntity>(Expression<Func<TEntity, bool>> filter)
		where TEntity : class, IEntity<Guid> => Repository<TEntity>().GetListAsync(filter, includeDetails: false);

	private static TransportReportPreviewDto Report(string[] columns, IEnumerable<object?[]> values,
		IEnumerable<Guid>? studentIds = null, Dictionary<string, decimal>? summary = null)
	{
		var keys = columns.Select(ColumnKey).ToArray();
		var rows = values.Select(value => keys.Select((column, index) => (column, value: Text(value[index])))
			.ToDictionary(pair => pair.column, pair => pair.value)).ToList();
		return new TransportReportPreviewDto
		{
			Columns = columns.Select((column, index) => new TransportReportColumnDto { Key = keys[index], Label = column, Numeric = IsNumericColumn(column) }).ToList(),
			Rows = rows,
			TotalCount = rows.Count,
			Summary = summary ?? new(),
			StudentIds = studentIds?.Distinct().ToArray() ?? []
		};
	}

	private static string ColumnKey(string label) => string.Concat(label.Where(char.IsLetterOrDigit)).ToLowerInvariant();

	private static bool IsNumericColumn(string column) => column is "Configured stops" or "Scheduled stops" or "Sequence" or "Capacity" or "Assigned students" or
		"Occupied seats" or "Available seats" or "Occupancy (%)" or "Pickup students" or "Drop students" or "Unique students" or
		"Configured stops" or "Published routes serving zone" or "Allocated students" or "Pending/hold requests (current)" or "Enrolled students (current)" or "Verified enrolled students" or
		"Transport users" or "Other enrolled students" or "Transport adoption (%)" or "Waiting days" or "Recorded roster" or "Boarded" or
		"Dropped off" or "Did not ride" or "Riders with exceptions" or "Seats" or "Published schedules" or "Days to expiry" or
		"Recorded cost (INR)" or "Experience (years)" or "Assigned students (period end)" or "Routes with recorded runs" or "Runs started" or
		"Runs completed" or "Recorded roster visits" or "Boardings" or "Drop-offs" or "Non-riders" or "Rider exceptions" or
		"Requests received" or "Approved (current status)" or "Pending / hold (current status)" or "Published routes (current)" or
		"Directional seat capacity (current)" or "Vehicles with expired documents (current)";

	private static string? Text(object? value) => value switch
	{
		DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
		DateTime date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
		DateTimeOffset timestamp => timestamp.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
		TimeOnly time => time.ToString("HH:mm", CultureInfo.InvariantCulture),
		decimal amount => amount.ToString("0.##", CultureInfo.InvariantCulture),
		IFormattable formatted => formatted.ToString(null, CultureInfo.InvariantCulture),
		_ => value?.ToString()
	};

	private static bool Matches(string? filter, string? value) => string.IsNullOrWhiteSpace(filter) ||
		string.Equals(filter, value, StringComparison.OrdinalIgnoreCase);

	private static bool MatchesDocument(string? filter, Guid? id, string name) => Matches(filter, name) ||
		(id.HasValue && Guid.TryParse(filter, out var documentId) && documentId == id);

	private static bool Within(DateTime date, ReportPeriod period) => period.From <= DateOnly.FromDateTime(date) &&
		DateOnly.FromDateTime(date) <= period.To;

	private static DateTime Timestamp(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
	private static DateTime SchoolDateStartUtc(DateOnly date, ReportPeriod period) => TimeZoneInfo.ConvertTimeToUtc(
		date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), period.TimeZone);

	private static string? JoinNames(IEnumerable<string?> names) => string.Join(", ", names.Where(name => !string.IsNullOrWhiteSpace(name))
		.Distinct().OrderBy(name => name, StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } joined ? joined : null;

	private sealed record ReportPeriod(DateOnly AsOf, DateOnly From, DateOnly To, DateOnly Today, TimeZoneInfo TimeZone);

	private sealed record StudentInfo(Guid Id, string? Name, string? GrNumber, Guid? StandardId, string? Standard,
		Guid? DivisionId, string? Division, StudentLifeCycleStatusEnum Status);

	internal async Task<Guid[]> GetScopedStudentIdsAsync(TransportReportRequestDto input) =>
		(await LoadStudentsAsync(input)).Select(student => student.Id).ToArray();

	private async Task<List<StudentInfo>> LoadStudentsAsync(TransportReportRequestDto input)
	{
		var tenantId = CurrentTenant.Id;
		var query = (await students.GetQueryableWithoutAutoIncludesAsync()).Where(student => student.TenantId == tenantId &&
			student.AcademicYearId == input.AcademicYearId);
		query = await studentScope.ApplyCurrentUserScopeAsync(query);
		if (input.StandardId.HasValue) query = query.Where(student => student.StandardId == input.StandardId);
		if (input.DivisionId.HasValue) query = query.Where(student => student.DivisionId == input.DivisionId);
		var current = await AsyncExecuter.ToListAsync(query.Select(student => new StudentInfo(student.Id,
			(student.FirstName ?? "") + " " + (student.MiddleName ?? "") + " " + (student.LastName ?? ""),
			student.GrNumber, student.StandardId, student.Standard != null ? student.Standard.Name : null,
			student.DivisionId, student.Division != null ? student.Division.Name : null, student.Status)));
		// An enrollment may belong to an earlier academic context even after the root Student moved.
		// Use the authorization of that specific enrollment, and keep names/identifiers from transport snapshots for those students.
		var enrollmentScope = LazyServiceProvider.LazyGetRequiredService<StudentRecordsEnrollmentScopeService>();
		var historical = await enrollmentScope.GetDirectoryProjectionAsync();
		var currentIds = current.Select(student => student.Id).ToArray();
		var divisionQuery = (await Repository<Division>().GetQueryableAsync()).Where(division => division.TenantId == tenantId);
		var prior = await AsyncExecuter.ToListAsync(from placement in historical
			where placement.Enrollment.AcademicYearId == input.AcademicYearId &&
				!Enumerable.Contains(currentIds, placement.Enrollment.StudentId) &&
				(!input.StandardId.HasValue || placement.Enrollment.StandardId == input.StandardId) &&
				(!input.DivisionId.HasValue || placement.Enrollment.DivisionId == input.DivisionId)
			join division in divisionQuery on placement.Enrollment.DivisionId equals (Guid?)division.Id into divisions
			from division in divisions.DefaultIfEmpty()
			orderby placement.Enrollment.IsActive descending, placement.Enrollment.CreationTime descending, placement.Enrollment.Id
			select new StudentInfo(placement.Enrollment.StudentId, null, null, placement.Enrollment.StandardId, placement.StandardName,
				placement.Enrollment.DivisionId, division == null ? null : division.Name,
				placement.Enrollment.IsActive ? StudentLifeCycleStatusEnum.Enrolled : StudentLifeCycleStatusEnum.InActive));
		current.AddRange(prior.DistinctBy(student => student.Id));
		return current;
	}

	private sealed record RiderAllocation(TransportMember Member, TransportMemberRouteAssignment Assignment,
		Guid? PickupStop, Guid? DropStop)
	{
		public Guid? StopFor(string direction) => direction == "Pickup" ? PickupStop : DropStop;
		public string Direction => PickupStop.HasValue && DropStop.HasValue ? "Both" : PickupStop.HasValue ? "Pickup" : DropStop.HasValue ? "Drop" : "Unknown";
	}

	private sealed record AllocationPopulation(Dictionary<Guid, StudentInfo> Students, List<TransportMember> Members,
		List<TransportMemberRouteAssignment> Assignments, List<TransportLegacyTripLink> LegacyLinks)
	{
		public RiderAllocation[] At(DateOnly date, IReadOnlyDictionary<Guid, TransportRoute> routes)
		{
			var snapshot = Timestamp(date);
			var byMember = Members.ToDictionary(member => member.Id);
			return Assignments.Where(assignment => assignment.EffectiveFrom <= snapshot &&
					(!assignment.EffectiveTo.HasValue || assignment.EffectiveTo > snapshot) && byMember.ContainsKey(assignment.MemberId))
				.OrderByDescending(assignment => assignment.EffectiveFrom).ThenBy(assignment => assignment.Id)
				.DistinctBy(assignment => assignment.MemberId).Select(assignment =>
				{
					var route = routes.GetValueOrDefault(assignment.RouteId);
					var legacy = !assignment.PickupStopId.HasValue && !assignment.DropStopId.HasValue;
					var direction = route == null ? null : ServiceDirection(route);
					return new RiderAllocation(byMember[assignment.MemberId], assignment,
						legacy && direction is "Pickup" or "Both" ? assignment.StopId : assignment.PickupStopId,
						legacy && direction is "Drop" or "Both" ? assignment.StopId : assignment.DropStopId);
				}).ToArray();
		}
	}

	private async Task<AllocationPopulation> LoadPopulationAsync(TransportReportRequestDto input, DateOnly from, DateOnly to,
		bool studentsOnly = false, bool allAssignments = true, bool withLegacyLinks = false)
	{
		var tenantId = CurrentTenant.Id;
		var yearId = input.AcademicYearId;
		var studentRows = await LoadStudentsAsync(input);
		var studentIds = studentRows.Select(student => student.Id).ToArray();
		var includeEmployees = !studentsOnly && !input.StandardId.HasValue && !input.DivisionId.HasValue;
		var members = await LoadAsync<TransportMember>(member => member.TenantId == tenantId && member.AcademicYearId == yearId &&
			(includeEmployees && member.MemberType == TransportMemberType.Employee ||
			 member.StudentId.HasValue && Enumerable.Contains(studentIds, member.StudentId.Value)));
		var memberIds = members.Select(member => member.Id).ToArray();
		var first = Timestamp(from);
		var last = Timestamp(to);
		var assignments = allAssignments ? await LoadAsync<TransportMemberRouteAssignment>(assignment =>
			assignment.TenantId == tenantId && assignment.AcademicYearId == yearId && Enumerable.Contains(memberIds, assignment.MemberId) &&
			assignment.EffectiveFrom <= last && (!assignment.EffectiveTo.HasValue || assignment.EffectiveTo > first)) : [];
		var assignmentIds = assignments.Select(assignment => assignment.Id).ToArray();
		var legacyLinks = allAssignments && withLegacyLinks ? await LoadAsync<TransportLegacyTripLink>(link => link.TenantId == tenantId &&
			link.AcademicYearId == yearId && link.Reviewed && Enumerable.Contains(assignmentIds, link.AssignmentId)) : [];
		return new(studentRows.ToDictionary(student => student.Id), members, assignments, legacyLinks);
	}

	private sealed record RouteData(Dictionary<Guid, TransportRoute> Routes, Dictionary<Guid, TransportStop> Stops,
		Dictionary<Guid, TransportZoneArea> Zones, List<TransportScheduledTrip> Trips, ILookup<Guid, TransportScheduledTripStop> TripStops,
		Dictionary<Guid, TransportVehicle> Vehicles, Dictionary<Guid, TransportStaff> Staff, Dictionary<Guid, Employee> Employees,
		ILookup<Guid, TransportRouteStop> ConfiguredStops);

	private async Task<RouteData> LoadRoutesAsync(TransportReportRequestDto input, bool withFleet = true, bool withZones = false, bool withStaff = false)
	{
		var tenantId = CurrentTenant.Id;
		var yearId = input.AcademicYearId;
		var routes = await LoadAsync<TransportRoute>(route => route.TenantId == tenantId && route.AcademicYearId == yearId);
		var routeIds = routes.Select(route => route.Id).ToArray();
		var configuredStops = input.ReportType == "RouteRegister" ? await LoadAsync<TransportRouteStop>(stop =>
			stop.TenantId == tenantId && Enumerable.Contains(routeIds, stop.RouteId)) : [];
		var trips = await LoadAsync<TransportScheduledTrip>(trip => trip.TenantId == tenantId && trip.AcademicYearId == yearId &&
			Enumerable.Contains(routeIds, trip.RouteId));
		var tripIds = trips.Select(trip => trip.Id).ToArray();
		var tripStops = await LoadAsync<TransportScheduledTripStop>(stop => stop.TenantId == tenantId && Enumerable.Contains(tripIds, stop.ScheduledTripId));
		var stops = await LoadAsync<TransportStop>(stop => stop.TenantId == tenantId && stop.AcademicYearId == yearId);
		var zones = withZones ? await LoadAsync<TransportZoneArea>(zone => zone.TenantId == tenantId && zone.AcademicYearId == yearId) : [];
		var vehicles = withFleet ? await LoadAsync<TransportVehicle>(vehicle => vehicle.TenantId == tenantId && vehicle.AcademicYearId == yearId) : [];
		var staff = withStaff ? await LoadAsync<TransportStaff>(person => person.TenantId == tenantId && person.AcademicYearId == yearId) : [];
		var employeeIds = staff.Select(person => person.EmployeeId).Distinct().ToArray();
		var employees = withStaff ? await LoadScopedEmployeesAsync(employeeIds) : [];
		return new(routes.ToDictionary(route => route.Id), stops.ToDictionary(stop => stop.Id), zones.ToDictionary(zone => zone.Id), trips,
			tripStops.ToLookup(stop => stop.ScheduledTripId), vehicles.ToDictionary(vehicle => vehicle.Id), staff.ToDictionary(person => person.Id),
			employees, configuredStops.ToLookup(stop => stop.RouteId));
	}

	private static string? ServiceDirection(TransportRoute route) => (route.PlanningServiceDirection ?? route.RouteType).Trim().ToLowerInvariant() switch
	{
		"pickup" or "pickup only" => "Pickup",
		"drop" or "drop only" => "Drop",
		"both" or "pickup & drop" or "pickup and drop" => "Both",
		_ => null
	};

	private static bool ServesDirection(string? direction, string? filter) => string.IsNullOrEmpty(filter) ||
		Matches(filter, direction) || (direction == "Both" && filter is "Pickup" or "Drop");

	private static string RouteStatus(TransportRoute route) => route.Status == TransportRecordStatus.Inactive ? "Inactive" : route.PublicationStatus;
	private static bool IsPublished(TransportScheduledTrip trip, RouteData data) => trip.PublishedAt.HasValue && !trip.NeedsReview &&
		trip.Direction is "Pickup" or "Drop" && data.Routes.GetValueOrDefault(trip.RouteId) is { Status: TransportRecordStatus.Active };

	private static string? StaffName(RouteData data, Guid? staffId) => staffId.HasValue && data.Staff.TryGetValue(staffId.Value, out var staff)
		? data.Employees.GetValueOrDefault(staff.EmployeeId)?.EmployeeName ?? "Assigned" : null;
	private static Guid[] NamedEmployees(RouteData data, IEnumerable<TransportScheduledTrip> trips) => trips
		.SelectMany(trip => new[] { trip.DriverStaffId, trip.AttendantStaffId }).OfType<Guid>()
		.Select(staffId => data.Staff.GetValueOrDefault(staffId)?.EmployeeId).OfType<Guid>()
		.Where(data.Employees.ContainsKey).Distinct().ToArray();
	private static string? VehicleName(RouteData data, Guid? id) => id.HasValue ? data.Vehicles.GetValueOrDefault(id.Value)?.RegistrationNo : null;
	private static string? StopName(RouteData data, Guid? stopId) => stopId.HasValue ? data.Stops.GetValueOrDefault(stopId.Value)?.StopName : null;
	private static string ZoneName(RouteData data, TransportStop stop) => Guid.TryParse(stop.ZoneId, out var zoneId)
		? data.Zones.GetValueOrDefault(zoneId)?.Name ?? "Unassigned zone" : stop.ZoneId ?? "Unassigned zone";
	private static bool MatchesZone(TransportReportRequestDto input, RouteData data, TransportStop stop) =>
		Matches(input.ZoneId, stop.ZoneId) || Matches(input.ZoneId, ZoneName(data, stop));
	private static bool MatchesTrip(TransportReportRequestDto input, TransportScheduledTrip trip) =>
		(!input.RouteId.HasValue || input.RouteId == trip.RouteId) && Matches(input.Direction, trip.Direction) &&
		(!input.VehicleId.HasValue || input.VehicleId == trip.VehicleId) &&
		(!input.StaffId.HasValue || input.StaffId == trip.DriverStaffId || input.StaffId == trip.AttendantStaffId);
	private static bool MatchesAllocation(TransportReportRequestDto input, RiderAllocation row) =>
		(!input.RouteId.HasValue || input.RouteId == row.Assignment.RouteId) && ServesDirection(row.Direction, input.Direction) &&
		(!input.StopId.HasValue || input.Direction != "Drop" && input.StopId == row.PickupStop || input.Direction != "Pickup" && input.StopId == row.DropStop);
	private static bool Covers(TransportScheduledTrip trip, RiderAllocation allocation, RouteData data, AllocationPopulation population) =>
		trip.RouteId == allocation.Assignment.RouteId && allocation.StopFor(trip.Direction) is { } stop &&
		data.TripStops[trip.Id].Any(link => link.StopId == stop) &&
		(!population.LegacyLinks.Any(link => link.AssignmentId == allocation.Assignment.Id && link.Direction == trip.Direction) ||
		 population.LegacyLinks.Any(link => link.AssignmentId == allocation.Assignment.Id && link.Direction == trip.Direction && link.ScheduledTripId == trip.Id));
}
