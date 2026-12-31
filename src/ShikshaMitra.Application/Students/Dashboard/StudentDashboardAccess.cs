using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
public class StudentDashboardAccess(StudentRecordsActorService actor, IUserScopeAccessService scopes,
	IPermissionChecker permissions, IRepository<AcademicYear, Guid> years) : ApplicationService
{
	internal async Task<(IdentityUser User, List<string> Roles)> ReadIdentityAsync()
	{
		if (!CurrentUser.IsAuthenticated || CurrentTenant.Id == null || CurrentUser.TenantId != CurrentTenant.Id)
			throw new AbpAuthorizationException();
		return await actor.ReadIdentityAsync(includeDetails: false);
	}

	internal sealed record Workspace(StudentModuleDashboardContextDto Context, MultiplePermissionGrantResult Grants)
	{
		internal bool Granted(string name) =>
			Grants.Result.TryGetValue(name, out var result) && result == PermissionGrantResult.Granted;
	}

	internal async Task<StudentModuleDashboardContextDto> ReadAsync(bool includeProfile = false) =>
		(await ReadAccessAsync(includeProfile, [])).Context;

	private async Task<Workspace> ReadAccessAsync(bool includeProfile, string[] actions)
	{
		var (user, roles) = await ReadIdentityAsync();
		var context = new StudentModuleDashboardContextDto
		{
			Mode = StudentModuleDashboardCatalog.ResolveMode(roles),
			DisplayName = user.Name ?? user.UserName
		};
		// Portal identities use persisted, verified associations, never broad staff scope.
		if (roles.Count > 0 && roles.All(role => role.Equals("student", StringComparison.OrdinalIgnoreCase) || role.Equals("parent", StringComparison.OrdinalIgnoreCase)))
		{
			context.Mode = "common";
			context.ScopeLabel = "Your linked student accounts";
			if (includeProfile)
				context.MyStudents = (await LazyServiceProvider.LazyGetRequiredService<StudentPortalAccessService>().GetMyStudentsAsync()).GroupBy(s => s.StudentId)
					.Select(group => new StudentModuleDashboardPersonalStudentDto
					{ StudentId = group.Key, Name = group.First().StudentName, Relationship = group.First().Relationship }).ToList();
			return new(context, new());
		}
		context.IsCommonStaff = roles.Count > 0 && context.Mode is ("common" or "leadership");
		var scope = await scopes.GetCurrentUserScopeAsync();
		context.ScopeLabel = !scope.HasAnyAccess ? "No academic scope is assigned" : scope.HasTenantWideScope() ? "School-wide access · permissions apply" : "Your assigned academic scope";
		var links = StudentModuleDashboardCatalog.Links
			.Where(link => link.Id != "birthdays" || context.Mode is "admin" or "principal").ToArray();
		var grants = await permissions.IsGrantedAsync(links.SelectMany(link => new[] { link.Permission, link.VisibilityPermission })
			.Concat(actions).Distinct(StringComparer.Ordinal).ToArray());
		var workspace = new Workspace(context, grants);
		foreach (var link in links)
			if (workspace.Granted(link.Permission) && workspace.Granted(link.VisibilityPermission)) context.Links.Add(link);
		if (!scope.HasAnyAccess) return workspace;
		if (context.Links.Any(link => link.Id is "directory" or "birthdays")) context.Sections.Add("records");
		if (context.Links.Any(link => link.Id is "inquiries" or "applications" or "onboarding")) context.Sections.Add("admissions");
		if (context.Links.Any(link => link.Id is "attendance" or "leave")) context.Sections.Add("attendance");
		return workspace;
	}

	internal async Task EnsureYearAsync(Guid yearId)
	{
		var scope = await scopes.GetCurrentUserScopeAsync();
		if (!scope.HasAnyAccess || !scope.HasTenantWideScope() && !scope.AcademicYearIds.Contains(yearId) ||
			!await years.AnyAsync(y => y.Id == yearId && y.TenantId == CurrentTenant.Id)) throw new AbpAuthorizationException();
	}

	internal async Task<StudentModuleDashboardContextDto> WorkspaceAsync(Guid yearId, bool? staff) =>
		(await WorkspaceAsync(yearId, staff, [])).Context;

	internal async Task<Workspace> WorkspaceAsync(Guid yearId, bool? staff, string[] actions)
	{
		var workspace = await ReadAccessAsync(includeProfile: false, actions);
		var context = workspace.Context;
		if (staff ?? context.IsCommonStaff)
		{
			if (!context.IsCommonStaff || context.Links.Count == 0) throw new AbpAuthorizationException();
		}
		else if (context.Mode is not ("admin" or "principal") || context.Sections.Count == 0)
			throw new AbpAuthorizationException();
		await EnsureYearAsync(yearId);
		return workspace;
	}

	internal async Task<StudentModuleDashboardFiltersDto> FiltersAsync(StudentModuleDashboardContextDto context, Guid yearId)
	{
		if (context.IsCommonStaff)
			return await LazyServiceProvider.LazyGetRequiredService<StudentStaffDashboardReader>().ReadFiltersAsync(context, yearId);
		var available = await LazyServiceProvider.LazyGetRequiredService<StudentDirectoryOptionsService>().GetDashboardOptionsAsync(yearId);
		return new() { Boards = available.Boards, Mediums = available.Mediums, Standards = available.Standards, Divisions = available.Divisions };
	}
}
