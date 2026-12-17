using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;

namespace ShikshaMitra.HR.ProfessionalManagement;

public record AppraisalActor(Guid TenantId, Guid UserId, Guid? EmployeeId, HashSet<string> Grants, UserScopeContext Scope)
{
	public bool Can(string action) => Grants.Contains(action);

	public void Require(string action)
	{
		if (!Can(action)) throw new AbpAuthorizationException();
	}
}

public class AppraisalAccess(ICurrentUser currentUser, ICurrentTenant currentTenant, HrReportingAccess identities,
	IPermissionChecker permissions, HrUserScopeAccessService scopes, HrEmployeeScopeQueryService employeeScope,
	IRepository<Employee, Guid> employees, IAsyncQueryableExecuter queryer,
	IRepository<IdentityUser, Guid> accounts, AdminPermissionAccess permissionRoles, IUserPermissionDenyStore denies) : ITransientDependency
{
	public async Task<AppraisalActor> GetActorAsync()
	{
		if (currentTenant.Id is not Guid tenantId || currentUser.Id is not Guid userId)
			throw new AbpAuthorizationException();

		var principal = await identities.PrincipalAsync(userId);
		var result = await permissions.IsGrantedAsync(principal, Permissions.All);
		var grants = Permissions.All.Where(action => result.Result.TryGetValue(action, out var grant) &&
			grant == PermissionGrantResult.Granted).ToHashSet(StringComparer.Ordinal);
		if (grants.Count == 0) throw new AbpAuthorizationException();

		var scope = await scopes.GetUserScopeAsync(userId);
		employeeScope.EnsureHasConcreteHrAccess(scope, "staff appraisal");
		var links = await queryer.ToListAsync((await employees.GetQueryableAsync())
			.Where(e => e.TenantId == tenantId && e.UserId == userId && e.EmployeeStatusType == EmployeeStatusType.Active)
			.Select(e => (Guid?)e.Id).Take(2));
		if (links.Count > 1) throw new AbpAuthorizationException();
		return new(tenantId, userId, links.SingleOrDefault(), grants, scope);
	}

	public async Task<IQueryable<Employee>> ScopedEmployeesAsync(AppraisalActor actor, Guid yearId) =>
		(await employeeScope.BuildScopedEmployeeQueryAsync(actor.Scope, new HrEmployeeScopeOptions { AcademicYearId = yearId }))
			.Where(e => e.TenantId == actor.TenantId && e.EmployeeStatusType == EmployeeStatusType.Active && e.UserId.HasValue);

	public async Task<Dictionary<Guid, Guid>> RequirePairsAsync(AppraisalActor actor, Guid yearId,
		IReadOnlyList<AppraisalAssignmentInput> assignments)
	{
		actor.Require(Permissions.Manage);
		var ids = assignments.SelectMany(a => new[] { a.EmployeeId, a.ReviewerId }).Distinct().ToArray();
		var staff = await ScopedEmployeesAsync(actor, yearId);
		var links = await queryer.ToListAsync(staff.Where(e => Enumerable.Contains(ids, e.Id))
			.Select(e => new { e.Id, UserId = e.UserId!.Value }));
		if (links.Count != ids.Length) throw new AbpAuthorizationException();
		var users = links.ToDictionary(e => e.Id, e => e.UserId);
		var userIds = users.Values.ToArray();
		// Ambiguous active links anywhere in this school make a named assignment unsafe.
		if (userIds.Distinct().Count() != ids.Length ||
			await queryer.CountAsync((await employees.GetQueryableAsync()).Where(e => e.TenantId == actor.TenantId &&
				e.EmployeeStatusType == EmployeeStatusType.Active && e.UserId.HasValue &&
				Enumerable.Contains(userIds, e.UserId.Value))) != ids.Length)
			throw new AbpAuthorizationException();

		if (assignments.Any(a => a.EmployeeId == a.ReviewerId))
			throw new BusinessException(AppraisalErrors.InvalidInput);

		// Load current active accounts, roles and denials once, while retaining the normal grant providers.
		var names = (await queryer.ToListAsync((await accounts.GetQueryableAsync())
			.Where(u => u.TenantId == actor.TenantId && u.IsActive && Enumerable.Contains(userIds, u.Id))
			.Select(u => new { u.Id, u.UserName }))).ToDictionary(u => u.Id, u => u.UserName);
		if (names.Count != userIds.Length) throw new BusinessException(AppraisalErrors.IneligibleAssignment);

		return await permissionRoles.WithActiveRoleSnapshotAsync(userIds, async roles =>
		{
			await denies.LoadForCurrentUnitOfWorkAsync(userIds);

			async Task RequireGrantAsync(Guid id, string action)
			{
				if (!roles.TryGetValue(id, out var currentRoles)) throw new BusinessException(AppraisalErrors.IneligibleAssignment);
				var principal = HrReportingAccess.CreatePrincipal(id, names[id], actor.TenantId, currentRoles);
				if (!await permissions.IsGrantedAsync(principal, action))
					throw new BusinessException(AppraisalErrors.IneligibleAssignment);
			}

			foreach (var employeeId in assignments.Select(a => a.EmployeeId).Distinct())
				await RequireGrantAsync(users[employeeId], Permissions.Self);

			// Check the reviewer's own scope once per group, independent of the manager's wider access.
			foreach (var group in assignments.GroupBy(a => a.ReviewerId))
			{
				var reviewer = users[group.Key];
				await RequireGrantAsync(reviewer, Permissions.Review);
				var scope = await scopes.GetUserScopeAsync(reviewer);
				if (!HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope))
					throw new BusinessException(AppraisalErrors.IneligibleAssignment);
				var subjects = group.Select(a => a.EmployeeId).Distinct().ToArray();
				var accessible = await ScopedEmployeesAsync(actor with { Scope = scope }, yearId);
				if (await queryer.CountAsync(accessible.Where(e => Enumerable.Contains(subjects, e.Id))) != subjects.Length)
					throw new BusinessException(AppraisalErrors.IneligibleAssignment);
			}
			return users;
		});
	}
}
