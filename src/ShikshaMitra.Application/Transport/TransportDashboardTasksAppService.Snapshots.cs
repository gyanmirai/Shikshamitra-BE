using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public partial class TransportDashboardTasksAppService
{
	private sealed record SnapshotRouteSet(TransportRoute[] Routes, Dictionary<Guid, HashSet<string>> Directions);

	private async Task<SnapshotRouteSet> GetSnapshotRoutesAsync(ReadScope scope)
	{
		var routeRows = await routes.GetListAsync(route => route.TenantId == scope.TenantId &&
			route.AcademicYearId == scope.YearId && (!scope.RouteId.HasValue || route.Id == scope.RouteId));
		var routeIds = routeRows.Select(route => route.Id).ToArray();
		if (routeIds.Length == 0) return new([], []);
		var knownDirections = await AsyncExecuter.ToListAsync((await trips.GetQueryableAsync()).Where(trip =>
			trip.TenantId == scope.TenantId && trip.AcademicYearId == scope.YearId && Enumerable.Contains(routeIds, trip.RouteId) &&
			trip.PublishedAt.HasValue && !trip.NeedsReview && (trip.Direction == "Pickup" || trip.Direction == "Drop"))
			.Select(trip => new { trip.RouteId, trip.Direction }));
		var directions = knownDirections.GroupBy(row => row.RouteId).ToDictionary(group => group.Key,
			group => group.Select(row => row.Direction).ToHashSet());
		foreach (var route in routeRows.Where(route => !directions.ContainsKey(route.Id)))
		{
			var fallback = TransportDashboardAnalytics.GetLegacyRouteDirections(route);
			if (fallback.Count > 0) directions.Add(route.Id, fallback);
		}
		return new(routeRows.Where(route => scope.Direction == "Both" ||
			directions.GetValueOrDefault(route.Id)?.Contains(scope.Direction) == true).ToArray(), directions);
	}

	private async Task<TransportDashboardTaskRowDto[]> ReadSnapshotMembersAsync(ReadScope scope)
	{
		var memberQuery = (await members.GetQueryableAsync()).Where(member => member.TenantId == scope.TenantId &&
			member.AcademicYearId == scope.YearId);
		var scopedEmployees = (await staffAccess.GetScopedEmployeesAsync()).Select(employee => employee.Id);
		if (await studentScope.CurrentUserHasAcademicYearWideScopeAsync(scope.YearId))
			memberQuery = memberQuery.Where(member => member.StudentId.HasValue ||
				(member.EmployeeId.HasValue && scopedEmployees.Contains(member.EmployeeId.Value)));
		else
		{
			var scopedStudents = await studentScope.ApplyCurrentUserScopeAsync(await students.GetQueryableWithoutAutoIncludesAsync());
			var enrollments = await enrollmentScope.GetQueryableAsync();
			var ids = scopedStudents.Where(student => student.AcademicYearId == scope.YearId).Select(student => student.Id)
				.Union(enrollments.Where(enrollment => enrollment.AcademicYearId == scope.YearId).Select(enrollment => enrollment.StudentId));
			memberQuery = memberQuery.Where(member => (member.StudentId.HasValue && ids.Contains(member.StudentId.Value)) ||
				(member.EmployeeId.HasValue && scopedEmployees.Contains(member.EmployeeId.Value)));
		}
		var timestamp = scope.ServiceDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var activeAssignments = (await assignments.GetQueryableAsync()).Where(assignment => assignment.TenantId == scope.TenantId &&
			assignment.AcademicYearId == scope.YearId && assignment.EffectiveFrom <= timestamp &&
			(assignment.EffectiveTo == null || assignment.EffectiveTo > timestamp));
		var joined = await AsyncExecuter.ToListAsync(from assignment in activeAssignments
			join member in memberQuery on assignment.MemberId equals member.Id
			select new { Assignment = assignment, Member = member });
		if (joined.Count == 0) return [];
		var memberById = joined.Select(row => row.Member).DistinctBy(member => member.Id).ToDictionary(member => member.Id);
		var routeSet = await GetSnapshotRoutesAsync(scope);
		var routeById = routeSet.Routes.ToDictionary(route => route.Id);
		// The overview first resolves an effective assignment per member, then applies route / direction and distinct source counts.
		return TransportDashboardAnalytics.EffectiveAssignments(joined.Select(row => row.Assignment), timestamp)
			.Select(assignment => (Assignment: assignment, Member: memberById[assignment.MemberId],
				Allocation: TransportDashboardAnalytics.ToAllocation(memberById[assignment.MemberId], assignment)))
			.Where(row => (!scope.RouteId.HasValue || row.Assignment.RouteId == scope.RouteId) &&
				TransportDashboardAnalytics.MatchesDirection(row.Allocation, scope.Direction) &&
				(scope.Direction == "Both" || routeSet.Directions.GetValueOrDefault(row.Assignment.RouteId)?.Contains(scope.Direction) == true))
			.DistinctBy(row => (row.Member.StudentId, row.Member.EmployeeId))
			.Select(row => new TransportDashboardTaskRowDto(row.Member.Id.ToString(), row.Member.DisplayName,
				FormatClass(row.Member.ClassName, row.Member.DivisionName) ?? row.Member.Role,
				row.Member.StudentId.HasValue ? "Student" : "Staff rider",
				routeById.GetValueOrDefault(row.Assignment.RouteId)?.RouteName,
				MemberDirection(row.Allocation, routeSet.Directions.GetValueOrDefault(row.Assignment.RouteId)),
				DateOnly.FromDateTime(row.Assignment.EffectiveFrom), null, "Active", new("member", row.Member.Id,
					row.Assignment.RouteId, Date: scope.ServiceDate, AssignmentId: row.Assignment.Id))).ToArray();
	}

	private static string? MemberDirection(TransportDashboardAnalytics.Allocation allocation, HashSet<string>? supported)
	{
		var pickup = allocation.PickupStopId.HasValue && (supported == null || supported.Contains("Pickup"));
		var drop = allocation.DropStopId.HasValue && (supported == null || supported.Contains("Drop"));
		return pickup && drop ? "Both" : pickup ? "Pickup" : drop ? "Drop" : null;
	}

	private async Task<TransportDashboardTaskRowDto[]> ReadSnapshotStaffAsync(ReadScope scope)
	{
		var filtered = scope.RouteId.HasValue || scope.Direction != "Both";
		var profileQuery = (await staff.GetQueryableAsync()).Where(profile => profile.TenantId == scope.TenantId &&
			profile.AcademicYearId == scope.YearId);
		if (filtered)
		{
			var assigned = (await GetPublishedTimingsAsync(scope)).SelectMany(trip => new[] { trip.DriverStaffId, trip.AttendantStaffId })
				.OfType<Guid>().Distinct().ToArray();
			profileQuery = profileQuery.Where(profile => Enumerable.Contains(assigned, profile.Id));
		}
		var employeesQuery = await staffAccess.GetScopedEmployeesAsync();
		var profileRows = await AsyncExecuter.ToListAsync(from profile in profileQuery
			join employee in employeesQuery on profile.EmployeeId equals employee.Id
			select new { profile.Id, profile.EmployeeId, profile.Role, profile.Status });

		var directory = filtered ? [] : await AsyncExecuter.ToListAsync(await staffAccess.GetDirectoryCandidatesAsync());
		var roles = profileRows.Select(row => (row.EmployeeId, row.Role)).Concat(directory.Where(row => row.EmployeeId.HasValue)
			.Select(row => (EmployeeId: row.EmployeeId!.Value, row.Role))).ToLookup(row => row.EmployeeId);
		var ids = roles.Select(group => group.Key).ToArray();
		if (ids.Length == 0) return [];
		var identities = await AsyncExecuter.ToListAsync(employeesQuery.Where(employee => Enumerable.Contains(ids, employee.Id))
			.Select(employee => new { employee.Id, employee.FirstName, employee.LastName, employee.EmployeeCode }));
		var byEmployee = profileRows.ToLookup(profile => profile.EmployeeId);
		return identities.Select(employee =>
		{
			// A directory candidate may also have a saved profile; count one employee and retain both assigned roles.
			var profile = byEmployee[employee.Id].OrderByDescending(row => row.Status == TransportStaffStatus.Active)
				.ThenBy(row => row.Role).ThenBy(row => row.Id).FirstOrDefault();
			var role = string.Join(" · ", roles[employee.Id].Select(row => row.Role).Distinct().OrderBy(value => value)
				.Select(value => value == TransportStaffRole.Driver ? "Driver" : "Attendant"));
			return new TransportDashboardTaskRowDto(employee.Id.ToString(), EmployeeDisplayName(employee.FirstName, null,
				employee.LastName, employee.EmployeeCode), null, $"{role} · {employee.EmployeeCode}", scope.RouteName,
				scope.Direction == "Both" ? null : scope.Direction, null, null,
				profile == null ? "Directory" : profile.Status.ToString(), profile == null
					? new("staff-directory", employee.Id) : new("staff", profile.Id));
		}).ToArray();
	}

	private async Task<QueueRows> ReadSnapshotVehiclesAsync(ReadScope scope, TransportDashboardTaskPageInput? page)
	{
		var query = (await vehicles.GetQueryableAsync()).Where(vehicle => vehicle.TenantId == scope.TenantId && vehicle.AcademicYearId == scope.YearId);
		if (scope.RouteId.HasValue || scope.Direction != "Both")
		{
			var assigned = (await GetPublishedTimingsAsync(scope)).Select(trip => trip.VehicleId).OfType<Guid>().Distinct().ToArray();
			query = query.Where(vehicle => Enumerable.Contains(assigned, vehicle.Id));
		}
		var overall = await AsyncExecuter.CountAsync(query);
		if (overall == 0 || page == null) return new([], overall, overall);
		var typeQuery = (await vehicleTypes.GetQueryableAsync()).Where(type => type.TenantId == scope.TenantId && type.AcademicYearId == scope.YearId);
		var projected = from vehicle in query
			join type in typeQuery on vehicle.VehicleTypeId equals type.Id into types
			from type in types.DefaultIfEmpty()
			select new { vehicle.Id, vehicle.RegistrationNo, vehicle.VehicleNo, vehicle.VehicleName, vehicle.Status,
				vehicle.SeatingCapacity, TypeName = type == null ? "Unknown type" : type.Name };
		var search = page.Search?.Trim().ToLowerInvariant();
		if (!string.IsNullOrWhiteSpace(search))
		{
			var active = "active".Contains(search, StringComparison.Ordinal);
			var inactive = "inactive".Contains(search, StringComparison.Ordinal);
			var maintenance = "maintenance".Contains(search, StringComparison.Ordinal);
			projected = projected.Where(vehicle => vehicle.RegistrationNo.ToLower().Contains(search) ||
				vehicle.VehicleNo.ToLower().Contains(search) || (vehicle.VehicleName != null && vehicle.VehicleName.ToLower().Contains(search)) ||
				vehicle.TypeName.ToLower().Contains(search) || (active && vehicle.Status == TransportVehicleStatus.Active) ||
				(inactive && vehicle.Status == TransportVehicleStatus.Inactive) || (maintenance && vehicle.Status == TransportVehicleStatus.Maintenance));
		}
		var total = string.IsNullOrWhiteSpace(search) ? overall : await AsyncExecuter.CountAsync(projected);
		var rows = await AsyncExecuter.ToListAsync(projected.OrderBy(row => row.RegistrationNo).ThenBy(row => row.Id)
			.Skip(page.SkipCount).Take(page.MaxResultCount));
		return new(rows.Select(row => new TransportDashboardTaskRowDto(row.Id.ToString(), row.RegistrationNo, null,
			$"{row.TypeName} · {row.SeatingCapacity} seats", scope.RouteName, scope.Direction == "Both" ? null : scope.Direction,
			null, null, row.Status.ToString(), new("vehicle", row.Id))).ToArray(), total, overall);
	}

	private async Task<TransportDashboardTaskRowDto[]> ReadSnapshotRoutesAsync(ReadScope scope)
	{
		var snapshot = await GetSnapshotRoutesAsync(scope);
		return snapshot.Routes.Select(route => new TransportDashboardTaskRowDto(route.Id.ToString(), route.RouteName, null,
			route.RouteCode, route.RouteName, RouteDirection(snapshot.Directions.GetValueOrDefault(route.Id)), null, null,
			route.IsPlanningDraft ? "Draft" : route.PublishedAt.HasValue ? "Published" : route.Status.ToString(), new("route", route.Id, route.Id))).ToArray();
	}

	private static string? RouteDirection(HashSet<string>? directions) => directions == null ? null :
		directions.Contains("Pickup") && directions.Contains("Drop") ? "Both" : directions.Contains("Pickup") ? "Pickup" : directions.Contains("Drop") ? "Drop" : null;
}
