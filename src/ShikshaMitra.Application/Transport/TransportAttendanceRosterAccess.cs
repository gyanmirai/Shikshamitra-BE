using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Transport;

public class TransportAttendanceRosterAccess(
	IUserScopeService userScopes,
	IUserScopeResolutionRepository identities,
	IRepository<Employee, Guid> employees,
	IRepository<TransportStaff, Guid> staff,
	IReadOnlyRepository<AcademicYear, Guid> years,
	IPermissionChecker permissions,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	public async Task<bool> CanAccessAsync(Guid tenantId, Guid userId, Guid yearId)
	{
		var scope = await userScopes.GetAssignedAcademicScopeAsync(userId);
		return scope.TenantId == tenantId && scope.HasAnyAccess && scope.HasAcademicYearWideScope(yearId);
	}

	internal async Task<Guid[]> GetYearsAsync(Guid tenantId, Guid userId)
	{
		var roles = await identities.GetRoleNamesAsync(userId) ?? throw new AbpAuthorizationException();
		var crew = await ActiveCrewAsync(tenantId);
		var ownYears = crew.Where(row => row.UserId == userId).Select(row => row.YearId);
		var schoolYears = (await years.GetQueryableAsync()).Where(year => year.TenantId == tenantId);
		var scope = await userScopes.GetAssignedAcademicScopeAsync(userId);
		var canUseOffice = scope.TenantId == tenantId && scope.HasAnyAccess &&
			await CanUseOfficeAsync(tenantId, userId, roles);
		var allYears = canUseOffice && scope.HasTenantWideScope();
		var officeYears = canUseOffice ? scope.WildcardBoardAcademicYearIds.ToArray() : Array.Empty<Guid>();
		return (await queries.ToListAsync(schoolYears.Where(year => allYears ||
			Enumerable.Contains(officeYears, year.Id) || ownYears.Contains(year.Id))
			.OrderByDescending(year => year.StartDate).ThenBy(year => year.Id).Select(year => year.Id))).ToArray();
	}

	internal async Task<AttendanceAccess> ResolveAsync(Guid tenantId, Guid userId, Guid yearId)
	{
		var roles = await identities.GetRoleNamesAsync(userId) ?? throw new AbpAuthorizationException();
		var officeYear = await CanAccessAsync(tenantId, userId, yearId);
		if (officeYear && await CanUseOfficeAsync(tenantId, userId, roles)) return AttendanceAccess.Office;

		var crew = await ActiveCrewAsync(tenantId);
		var profiles = await queries.ToListAsync(crew.Where(row => row.UserId == userId && row.YearId == yearId));
		if (profiles.Count == 0 && !officeYear && !await IsCrewAsync(tenantId, userId, roles))
			throw new AbpAuthorizationException();
		return new(false, profiles.Where(row => row.Role == TransportStaffRole.Driver).Select(row => row.StaffId).ToArray(),
			profiles.Where(row => row.Role == TransportStaffRole.Conductor).Select(row => row.StaffId).ToArray());
	}

	private async Task<bool> CanUseOfficeAsync(Guid tenantId, Guid userId, IReadOnlyCollection<string> roles) =>
		await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Transport.Attendance.OfficeScopeView) ||
		!await IsCrewAsync(tenantId, userId, roles);

	private async Task<bool> IsCrewAsync(Guid tenantId, Guid userId, IReadOnlyCollection<string> roles)
	{
		if (roles.Any(role => TransportStaffEnrollmentAccess.DirectoryRoleNames.Contains(role, StringComparer.OrdinalIgnoreCase))) return true;
		// Inactive or other-year crew must not fall through to the existing office path.
		var ownEmployees = (await employees.GetQueryableAsync()).Where(employee => employee.TenantId == tenantId && employee.UserId == userId);
		var allStaff = await staff.GetQueryableAsync();
		return await queries.AnyAsync(ownEmployees.Where(employee =>
			(employee.Role != null && Enumerable.Contains(TransportStaffEnrollmentAccess.DirectoryRoleNames, employee.Role.NormalizedName)) ||
			allStaff.Any(profile => profile.TenantId == tenantId && profile.EmployeeId == employee.Id)));
	}

	internal async Task CaptureCrewAsync(TransportAttendanceRun run, TransportScheduledTrip trip)
	{
		var crew = await ActiveCrewAsync(run.TenantId!.Value);
		var assigned = await queries.ToListAsync(crew.Where(row => row.YearId == run.AcademicYearId &&
			((row.Role == TransportStaffRole.Driver && row.StaffId == trip.DriverStaffId) ||
			 (row.Role == TransportStaffRole.Conductor && row.StaffId == trip.AttendantStaffId))));
		run.SetCrew(assigned.Find(row => row.Role == TransportStaffRole.Driver)?.UserId,
			assigned.Find(row => row.Role == TransportStaffRole.Conductor)?.UserId);
	}

	private async Task<IQueryable<CrewMember>> ActiveCrewAsync(Guid tenantId) =>
		from employee in await employees.GetQueryableAsync()
		join profile in await staff.GetQueryableAsync() on employee.Id equals profile.EmployeeId
		where employee.TenantId == tenantId && employee.UserId.HasValue &&
			(employee.EmployeeStatusType == null || employee.EmployeeStatusType == EmployeeStatusType.Active) &&
			profile.TenantId == tenantId && profile.Status == TransportStaffStatus.Active && profile.AcademicYearId.HasValue
		select new CrewMember { StaffId = profile.Id, YearId = profile.AcademicYearId.Value, UserId = employee.UserId.Value, Role = profile.Role };

	private sealed class CrewMember
	{
		public Guid StaffId { get; init; }
		public Guid YearId { get; init; }
		public Guid UserId { get; init; }
		public TransportStaffRole Role { get; init; }
	}
}

internal sealed record AttendanceAccess(bool IsOffice, Guid[] Drivers, Guid[] Conductors)
{
	internal static AttendanceAccess Office { get; } = new(true, [], []);

	internal IQueryable<TransportScheduledTrip> FilterTrips(IQueryable<TransportScheduledTrip> trips) =>
		IsOffice ? trips : trips.Where(trip =>
			(trip.DriverStaffId.HasValue && Enumerable.Contains(Drivers, trip.DriverStaffId.Value)) ||
			(trip.AttendantStaffId.HasValue && Enumerable.Contains(Conductors, trip.AttendantStaffId.Value)));
}
