using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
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
	IRepository<Employee, Guid> employees, IAsyncQueryableExecuter queryer) : ITransientDependency
{
	public async Task<AppraisalActor> GetActorAsync()
	{
		if (currentTenant.Id is not Guid tenantId || currentUser.Id is not Guid userId)
			throw new AbpAuthorizationException();

		var principal = await identities.PrincipalAsync(userId);
		var grants = new HashSet<string>(StringComparer.Ordinal);
		foreach (var action in Permissions.All)
		{
			if (await permissions.IsGrantedAsync(principal, action)) grants.Add(action);
		}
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

		foreach (var assignment in assignments)
		{
			if (assignment.EmployeeId == assignment.ReviewerId) throw new BusinessException(AppraisalErrors.InvalidInput);
			await RequireGrantAsync(users[assignment.EmployeeId], Permissions.Self);
		}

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
	}

	private async Task RequireGrantAsync(Guid userId, string action)
	{
		try
		{
			if (await permissions.IsGrantedAsync(await identities.PrincipalAsync(userId), action)) return;
		}
		catch (AbpAuthorizationException)
		{
			// Both employees are already in manager scope. Do not expose which identity is inactive.
			throw new BusinessException(AppraisalErrors.IneligibleAssignment);
		}
		throw new BusinessException(AppraisalErrors.IneligibleAssignment);
	}
}
