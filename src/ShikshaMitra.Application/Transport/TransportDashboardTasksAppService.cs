using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
[Authorize(ShikshaMitraSubModulePermissions.TransportDashboard)]
public partial class TransportDashboardTasksAppService(
	TransportAcademicScope academicScope,
	NotificationSchoolTimeZone timeZones,
	TransportAttendanceRosterAccess rosterAccess,
	TransportStaffEnrollmentAccess staffAccess,
	StudentScopeAccessService studentScope,
	IStudentRepository students,
	StudentRecordsEnrollmentScopeService enrollmentScope,
	TransportDashboardSeatReader seatReader,
	TransportPricingModelReader pricing,
	TransportRouteStopPricingReader stopPricing,
	IRepository<TransportApplication, Guid> requests,
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportScheduledTrip, Guid> trips,
	IRepository<TransportAttendanceRun, Guid> runs,
	IRepository<TransportMember, Guid> members,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	IRepository<TransportVehicle, Guid> vehicles,
	IRepository<TransportVehicleType, Guid> vehicleTypes,
	IRepository<TransportStaff, Guid> staff,
	IRepository<Employee, Guid> employees,
	IRepository<TransportVehicleCompliance, Guid> compliance,
	IRepository<TransportVehicleMaintenanceRecord, Guid> maintenance,
	IRepository<TransportRequiredVehicleDocument, Guid> requiredDocuments,
	IRepository<TransportVehicleDocument, Guid> documents,
	IRepository<TransportRouteStop, Guid> routeStops,
	IRepository<TransportStop, Guid> stops) : ApplicationService, ITransportDashboardTasksAppService
{
	internal sealed record QueueDefinition(string Id, string Label, string Category, string Priority, string Permission);
	internal static readonly QueueDefinition[] Definitions =
	[
		new("expired-documents", "Expired documents", "vehicles", "overdue", Permissions.VehicleManagement.View),
		new("expired-licences", "Expired driving licences", "staff", "overdue", Permissions.TransportStaffManagement.View),
		new("service-overdue", "Overdue vehicle service", "vehicles", "overdue", Permissions.VehicleManagement.View),
		new("unmarked-attendance", "Unmarked student attendance", "attendance", "dueToday", Permissions.Attendance.View),
		new("incomplete-attendance", "Incomplete attendance", "attendance", "dueToday", Permissions.Attendance.View),
		new("service-today", "Vehicle service due today", "vehicles", "dueToday", Permissions.VehicleManagement.View),
		new("pending-requests", "Pending transport requests", "requests", "pending", Permissions.ApplicationManagement.View),
		new("unassigned-seats", "Unassigned seats", "seating", "pending", Permissions.ApplicationManagement.View),
		new("assignment-gaps", "Vehicle / driver assignments", "routes", "pending", Permissions.RouteManagement.View),
		new("fare-pending", "Fare setup pending", "pricing", "pending", Permissions.Settings_FeeConfiguration.View),
		new("missing-documents", "Missing required documents", "vehicles", "pending", Permissions.VehicleManagement.View),
		new("service-due", "Vehicle service due", "vehicles", "pending", Permissions.VehicleManagement.View)
	];
	internal static readonly QueueDefinition[] SnapshotDefinitions =
	[
		new("snapshot-members", "Total Members", "requests", "pending", Permissions.ApplicationManagement.View),
		new("snapshot-staff", "Total Staff", "staff", "pending", Permissions.TransportStaffManagement.View),
		new("snapshot-vehicles", "Total Vehicles", "vehicles", "pending", Permissions.VehicleManagement.View),
		new("snapshot-routes", "Total Routes", "routes", "pending", Permissions.RouteManagement.View)
	];

	private sealed record ReadScope(Guid TenantId, Guid UserId, Guid YearId, DateTimeOffset Now,
		DateOnly Today, DateOnly ServiceDate, TimeOnly LocalTime, TimeZoneInfo TimeZone, Guid? RouteId, string Direction,
		string? RouteName)
	{
		internal TransportVehicle[]? Fleet { get; set; }
		internal TransportScheduledTrip[]? PublishedTimings { get; set; }
		internal List<TransportAttendanceRun>? AttendanceRuns { get; set; }
		internal Dictionary<Guid, Guid>? AttendanceRouteIds { get; set; }
		internal TransportDashboardTaskRowDto[]? MaintenanceRows { get; set; }
	}

	private sealed record QueueRows(TransportDashboardTaskRowDto[] Items, int Total, int Overall);

	public virtual async Task<TransportDashboardTasksDto> GetAsync(TransportDashboardTaskInput input)
	{
		var scope = await ResolveAsync(input);
		var visible = await GetVisibleDefinitionsAsync(scope);
		var queues = new List<TransportDashboardTaskQueueDto>();
		foreach (var definition in visible)
		{
			var rows = await ReadQueueAsync(scope, definition.Id, null);
			queues.Add(ToQueue(definition, rows.Total, scope));
		}
		return new(scope.Now, scope.ServiceDate, queues.ToArray(), scope.RouteName);
	}

	public virtual async Task<TransportDashboardTaskPageDto> GetQueueAsync(string queue, TransportDashboardTaskPageInput input)
	{
		var definition = Definitions.Concat(SnapshotDefinitions).FirstOrDefault(item => item.Id == queue)
			?? throw Invalid("queue", "Choose a valid task queue.");
		var scope = await ResolveAsync(input);
		if (!await CanReadAsync(scope, definition)) throw new AbpAuthorizationException();
		var rows = await ReadQueueAsync(scope, definition.Id, input);
		return new(ToQueue(definition, rows.Overall, scope), rows.Items, rows.Total);
	}

	private async Task<ReadScope> ResolveAsync(TransportDashboardTaskInput input)
	{
		if (CurrentTenant.Id is not Guid tenantId || CurrentUser.Id is not Guid userId) throw new AbpAuthorizationException();
		var year = await academicScope.EnsureAsync(input.AcademicYearId, "Transport dashboard tasks");
		var direction = NormalizeDirection(input.Direction);
		string? routeName = null;
		if (input.RouteId.HasValue)
		{
			routeName = await AsyncExecuter.FirstOrDefaultAsync((await routes.GetQueryableAsync()).Where(route =>
				route.Id == input.RouteId && route.TenantId == tenantId && route.AcademicYearId == year.Id).Select(route => route.RouteName));
			if (routeName == null) throw Invalid("routeId", "Choose a route in the selected academic year.");
		}
		var clockNow = Clock.Now;
		var now = new DateTimeOffset(clockNow.Kind == DateTimeKind.Unspecified
			? DateTime.SpecifyKind(clockNow, DateTimeKind.Utc) : clockNow.ToUniversalTime());
		var timeZone = await timeZones.GetAsync();
		var local = TimeZoneInfo.ConvertTime(now, timeZone);
		var today = DateOnly.FromDateTime(local.DateTime);
		var firstDay = DateOnly.FromDateTime(year.StartDate);
		var lastDay = DateOnly.FromDateTime(year.EndDate);
		var date = input.Date ?? (today < firstDay ? firstDay : today > lastDay ? lastDay : today);
		if (date < firstDay || date > lastDay) throw Invalid("date", "Choose a date in the selected academic year.");
		return new(tenantId, userId, year.Id, now, today, date, TimeOnly.FromDateTime(local.DateTime), timeZone, input.RouteId, direction, routeName);
	}

	private async Task<QueueDefinition[]> GetVisibleDefinitionsAsync(ReadScope scope)
	{
		var result = new List<QueueDefinition>();
		var permissions = new Dictionary<string, bool>();
		foreach (var item in Definitions)
		{
			if (!permissions.TryGetValue(item.Permission, out var granted))
			{
				granted = await CanReadAsync(scope, item);
				permissions[item.Permission] = granted;
			}
			if (granted) result.Add(item);
		}
		return result.ToArray();
	}

	private async Task<bool> CanReadAsync(ReadScope scope, QueueDefinition definition)
	{
		if (!await AuthorizationService.IsGrantedAsync(definition.Permission)) return false;
		if (definition.Category == "pricing" && !await AuthorizationService.IsGrantedAsync(Permissions.RouteManagement.View)) return false;
		return definition.Category != "attendance" ||
			await rosterAccess.CanAccessAsync(scope.TenantId, scope.UserId, scope.YearId) &&
			(await rosterAccess.ResolveAsync(scope.TenantId, scope.UserId, scope.YearId)).IsOffice;
	}

	private async Task<QueueRows> ReadQueueAsync(ReadScope scope, string id, TransportDashboardTaskPageInput? page)
	{
		if (id == "pending-requests") return await ReadRequestsAsync(scope, page);
		if (id == "snapshot-vehicles") return await ReadSnapshotVehiclesAsync(scope, page);
		var rows = id switch
		{
			"expired-documents" => await ReadExpiredDocumentsAsync(scope),
			"expired-licences" => await ReadExpiredLicencesAsync(scope),
			"unmarked-attendance" or "incomplete-attendance" => await ReadAttendanceAsync(scope, id == "unmarked-attendance"),
			"unassigned-seats" => await ReadSeatsAsync(scope),
			"assignment-gaps" => await ReadAssignmentGapsAsync(scope),
			"fare-pending" => await ReadFarePendingAsync(scope),
			"missing-documents" => await ReadMissingDocumentsAsync(scope),
			"service-overdue" or "service-today" or "service-due" => (await ReadServiceDueAsync(scope))
				.Where(row => id == "service-overdue" ? row.Status == "Overdue" : id == "service-today" ? row.Status == "Due today" : row.Status == "Due soon").ToArray(),
			"snapshot-members" => await ReadSnapshotMembersAsync(scope),
			"snapshot-staff" => await ReadSnapshotStaffAsync(scope),
			"snapshot-routes" => await ReadSnapshotRoutesAsync(scope),
			_ => throw Invalid("queue", "Choose a valid task queue.")
		};
		return page == null ? new([], rows.Length, rows.Length) : Page(rows, page);
	}

	internal static string NormalizeDirection(string? value) => value?.Trim().ToLowerInvariant() switch
	{
		null or "" or "both" => "Both",
		"pickup" => "Pickup",
		"drop" => "Drop",
		_ => throw Invalid("direction", "Choose Both, Pickup or Drop.")
	};

	private static TransportDashboardTaskQueueDto ToQueue(QueueDefinition definition, int count, ReadScope scope) =>
		new(definition.Id, definition.Label, definition.Category,
			definition.Category == "attendance" && scope.ServiceDate < scope.Today ? "overdue" : definition.Priority, count);

	internal static bool MatchesSearch(TransportDashboardTaskRowDto item, string? search) =>
		string.IsNullOrWhiteSpace(search) || new[] { item.Name, item.ClassName, item.Detail, item.RouteName, item.Direction, item.Status }
			.Any(value => value?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true);

	private static QueueRows Page(TransportDashboardTaskRowDto[] rows, TransportDashboardTaskPageInput page)
	{
		var filtered = rows.Where(item => MatchesSearch(item, page.Search)).OrderBy(row => row.DueDate ?? DateOnly.MaxValue)
			.ThenByDescending(row => row.Date).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Id).ToArray();
		return new(filtered.Skip(page.SkipCount).Take(page.MaxResultCount).ToArray(), filtered.Length, rows.Length);
	}

	private static AbpValidationException Invalid(string field, string message) =>
		new(message, [new ValidationResult(message, [field])]);

	private static string? FormatClass(string? name, string? division) =>
		string.IsNullOrWhiteSpace(name) ? null : string.IsNullOrWhiteSpace(division) ? name : $"{name} · {division}";
}
