using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.Security.UserScope;

public sealed class EfCoreUserScopeResolutionRepository(
	IDbContextProvider<EmployeeDirectoryDbContext> contexts, ICurrentTenant tenant)
    : IUserScopeResolutionRepository, ITransientDependency
{
	public async Task<ScopeYearProfile?> GetYearProfileAsync(Guid userId, Guid? academicYearId, CancellationToken cancellationToken)
	{
		var db = await contexts.GetDbContextAsync();
		var school = tenant.Id;
		var years = db.Set<AcademicYear>().AsNoTracking().Where(year => year.TenantId == school);
		if (academicYearId.HasValue) years = years.Where(year => year.Id == academicYearId.Value);

		// Keep a missing account distinct from an existing account in a school without years.
		// Role membership and child grants are evaluated separately against live data.
		var rows = await (from account in db.Set<IdentityUser>().AsNoTracking().IgnoreAutoIncludes()
			where account.Id == userId && account.TenantId == school
			from year in years.DefaultIfEmpty()
			select new
			{
				account.UserName, account.Email,
				Year = year == null ? null : new ScopeYear(year.Id, year.Name, year.StartDate)
			}).ToListAsync(cancellationToken);
		return rows.Count == 0 ? null : new ScopeYearProfile(rows[0].UserName, rows[0].Email,
			rows.Select(row => row.Year).OfType<ScopeYear>().ToList());
	}

	public async Task<List<Guid>> GetActiveUserIdsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
	{
		if (userIds.Count == 0) return [];
		var ids = userIds.Distinct().ToArray();
		var db = await contexts.GetDbContextAsync();
		return await db.Set<IdentityUser>().IgnoreAutoIncludes().AsNoTracking()
			.Where(user => user.TenantId == tenant.Id && user.IsActive && Enumerable.Contains(ids, user.Id))
			.Select(user => user.Id).ToListAsync(cancellationToken);
	}

	public async Task<Dictionary<Guid, List<string>>> GetActiveRoleNamesByUserIdsAsync(
		IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
	{
		if (userIds.Count == 0) return [];
		var db = await contexts.GetDbContextAsync();
		var users = db.Set<IdentityUser>().IgnoreAutoIncludes().AsNoTracking()
			.Where(user => user.TenantId == tenant.Id && user.IsActive);
		if (userIds.Count == 1)
		{
			var userId = userIds.First();
			users = users.Where(user => user.Id == userId);
		}
		else
		{
			var ids = userIds.ToArray();
			users = users.Where(user => Enumerable.Contains(ids, user.Id));
		}

		return await ReadRoleNamesAsync(db, users, cancellationToken);
	}

    public async Task<List<string>?> GetRoleNamesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var roles = await GetActiveRoleNamesByUserIdsAsync([userId], cancellationToken);
        return roles.GetValueOrDefault(userId);
    }

    public async Task<Dictionary<Guid, List<string>>> GetRoleNamesByUserIdsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        if (userIds.Count == 0) return [];
        var ids = userIds.Distinct().ToArray();
        var db = await contexts.GetDbContextAsync();
        var users = db.Set<IdentityUser>().IgnoreAutoIncludes().AsNoTracking()
            .Where(user => user.TenantId == tenant.Id && Enumerable.Contains(ids, user.Id));
        return await ReadRoleNamesAsync(db, users, cancellationToken);
    }

	private async Task<Dictionary<Guid, List<string>>> ReadRoleNamesAsync(EmployeeDirectoryDbContext db,
        IQueryable<IdentityUser> users, CancellationToken cancellationToken)
    {
        // The outer query already filters the actors. Keep users without roles in the result.
        var memberships = from membership in db.Set<IdentityUserRole>()
                          join role in db.Set<IdentityRole>() on membership.RoleId equals role.Id
                          where membership.TenantId == tenant.Id && role.TenantId == tenant.Id
                          select new { membership.UserId, RoleName = role.Name };
        var rows = await (from user in users
                          join membership in memberships on user.Id equals membership.UserId into userRoles
                          from membership in userRoles.DefaultIfEmpty()
                          select new { user.Id, RoleName = (string?)membership!.RoleName })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(row => row.Id).ToDictionary(group => group.Key,
            group => group.Select(row => row.RoleName).OfType<string>().Distinct(StringComparer.Ordinal).ToList());
    }

	public async Task<bool> HasClassTeacherAssignmentAsync(Guid userId, Guid? academicYearId, CancellationToken cancellationToken = default)
	{
		if (tenant.Id is not Guid school) return false;
		var db = await contexts.GetDbContextAsync();
		var assignments = db.Set<ClassTeacher>().Where(assignment => assignment.TenantId == school &&
			assignment.Status == ClassTeacherAssignmentStatus.Active);
		if (academicYearId is Guid year)
			assignments = assignments.Where(assignment => assignment.AcademicYearId == year);

		// Keep the indexed account lookup independent of assignment rows and inside the same statement.
		var teacherIds = db.Set<Employee>()
			.Where(employee => employee.TenantId == school && employee.UserId == userId)
			.Select(employee => employee.Id);
		return await assignments.AnyAsync(assignment => teacherIds.Contains(assignment.TeacherId), cancellationToken);
	}

	public async Task<bool?> FindReporteeStatusAsync(Guid userId, CancellationToken cancellationToken = default)
	{
		if (tenant.Id is not Guid school || userId == Guid.Empty) return null;
		var db = await contexts.GetDbContextAsync();
		var employees = db.Set<Employee>().IgnoreAutoIncludes().AsNoTracking()
			.Where(employee => employee.TenantId == school);

		// Every path to another employee starts with a direct report distinct from the manager.
		// Keep both candidate managers even if only one has reports, so duplicates never grant access.
		var statuses = await employees.Where(manager => manager.UserId == userId)
			.OrderBy(manager => manager.Id).Take(2)
			.Select(manager => employees.Any(report => report.ReportingManagerId == manager.Id && report.Id != manager.Id))
			.ToListAsync(cancellationToken);
		return statuses.Count == 1 ? statuses[0] : null;
	}

    public async Task<List<ScopeReportingEmployee>> GetReportingHierarchyAsync(CancellationToken cancellationToken = default)
    {
        var db = await contexts.GetDbContextAsync();
        return await db.Set<Employee>().IgnoreAutoIncludes().AsNoTracking()
            .Where(employee => employee.TenantId == tenant.Id)
            .Select(employee => new ScopeReportingEmployee(employee.Id, employee.UserId, employee.ReportingManagerId))
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> HasActiveTenantWideAssignmentAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (tenant.Id is not Guid school) return false;
        var db = await contexts.GetDbContextAsync();
        var candidates = await ActiveYearlessAssignments(db, school, userId).ToListAsync(cancellationToken);
        // A yearless assignment can still be restricted to a board, stage, standard or division.
        return candidates.Any(assignment => assignment.GrantsAllAcademicYears());
    }

    internal static IQueryable<UserScopeAssignment> ActiveYearlessAssignments(
        EmployeeDirectoryDbContext db, Guid school, Guid userId)
    {
        var users = db.Set<IdentityUser>().IgnoreAutoIncludes().AsNoTracking()
            .Where(user => user.TenantId == school && user.Id == userId && user.IsActive);
        return AssignmentsForUsers(db, users, school).Where(assignment => assignment.AcademicYearId == null);
    }

    public async Task<List<UserScopeAssignment>> GetAssignmentsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        if (userIds.Count == 0) return [];
        var db = await contexts.GetDbContextAsync();
        var users = db.Set<IdentityUser>().IgnoreAutoIncludes().AsNoTracking()
            .Where(user => user.TenantId == tenant.Id && userIds.Contains(user.Id));
        return await AssignmentsForUsers(db, users, tenant.Id).ToListAsync(cancellationToken);
    }

    private static IQueryable<UserScopeAssignment> AssignmentsForUsers(
		EmployeeDirectoryDbContext db, IQueryable<IdentityUser> users, Guid? school)
    {
        var roles = from user in users
                    from membership in user.Roles
                    join role in db.Set<IdentityRole>() on membership.RoleId equals role.Id
                    where role.TenantId == school
                    select role.Name;
        var validUsers = users.Select(user => user.Id);
        return db.Set<UserScopeAssignment>().AsNoTracking()
            .Where(assignment => assignment.TenantId == school && assignment.IsActive && !assignment.IsDeleted &&
                ((assignment.UserId.HasValue && validUsers.Contains(assignment.UserId.Value)) ||
                 (assignment.RoleName != null && roles.Contains(assignment.RoleName))));
    }
}
