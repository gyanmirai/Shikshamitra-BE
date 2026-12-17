using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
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
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.TeacherPerformancePilot;

namespace ShikshaMitra.HR.ProfessionalManagement;

public record TeacherPilotActor(Guid TenantId, Guid UserId, Guid? EmployeeId, TeacherPilotMode Mode,
	bool Coaching, bool Cpd, HashSet<string> Grants, UserScopeContext Scope)
{
	public bool Can(string action) => Grants.Contains(action);

	public void Require(string action)
	{
		if (!Can(action)) throw new AbpAuthorizationException();
	}

	public void RequireLane(bool coaching, bool writing = false)
	{
		if (!(coaching ? Coaching : Cpd)) throw new AbpAuthorizationException();
		if (writing) RequireWritable();
	}

	public void RequireWritable()
	{
		if (Mode == TeacherPilotMode.Paused) throw new BusinessException(TeacherPilotErrors.Paused);
	}
}

public class TeacherPerformancePilotAccess(IConfiguration configuration, IHostEnvironment environment,
	ICurrentUser currentUser, ICurrentTenant currentTenant, HrReportingAccess identities, IPermissionChecker permissions,
	HrUserScopeAccessService scopes, HrEmployeeScopeQueryService employeeScope, IRepository<Employee, Guid> employees,
	IRepository<SchoolCpdPeriod, Guid> cpdPeriods,
	IAsyncQueryableExecuter queryer, ITeacherPilotWriteLock writeLock) : ITransientDependency
{
	public async Task<TeacherPilotActor> GetActorAsync(bool writing = false)
	{
		if (currentTenant.Id is not Guid tenantId || currentUser.Id is not Guid userId)
			throw new AbpAuthorizationException();

		var setting = configuration.GetSection($"TeacherPerformancePilot:Tenants:{tenantId:D}");
		var mode = RequireEnabledMode(setting, tenantId);
		if (writing)
		{
			// Check current availability, identity, and scope after waiting for any preceding write.
			await writeLock.AcquireAsync(tenantId);
			mode = RequireEnabledMode(setting, tenantId);
		}

		var principal = await identities.PrincipalAsync(userId);
		var grants = new HashSet<string>(StringComparer.Ordinal);
		foreach (var action in Permissions.All)
		{
			if (await permissions.IsGrantedAsync(principal, action)) grants.Add(action);
		}
		if (grants.Count == 0) throw new AbpAuthorizationException();

		var scope = await scopes.GetUserScopeAsync(userId);
		employeeScope.EnsureHasConcreteHrAccess(scope, "teacher performance");
		var activeEmployeeIds = await queryer.ToListAsync(
			(await employees.GetQueryableAsync()).Where(x => x.TenantId == tenantId &&
				x.UserId == userId && x.EmployeeStatusType == EmployeeStatusType.Active)
				.Select(x => (Guid?)x.Id).Take(2));
		// Deny ambiguous links before deriving operator or self-service access.
		if (activeEmployeeIds.Count > 1) throw new AbpAuthorizationException();
		return new TeacherPilotActor(tenantId, userId, activeEmployeeIds.FirstOrDefault(), mode, setting.GetValue("Coaching", true),
			setting.GetValue("Cpd", true), grants, scope);
	}

	public bool UsesSchoolCpdWorkspace(Guid tenantId) =>
		configuration.GetValue($"SchoolCpd:Tenants:{tenantId:D}:Enabled", true);

	public Task<bool> HasSchoolCpdPeriodsAsync(Guid tenantId) =>
		cpdPeriods.AnyAsync(x => x.TenantId == tenantId);

	private TeacherPilotMode RequireEnabledMode(IConfiguration setting, Guid tenantId)
	{
		var modeText = setting["Mode"] ?? nameof(TeacherPilotMode.Live);
		if (!Enum.TryParse<TeacherPilotMode>(modeText, ignoreCase: true, out var mode) ||
			!string.Equals(modeText, mode.ToString(), StringComparison.OrdinalIgnoreCase) ||
			mode == TeacherPilotMode.Disabled ||
			(mode == TeacherPilotMode.Synthetic && !AllowsSynthetic(tenantId)))
			throw new AbpAuthorizationException();
		return mode;
	}

	private bool AllowsSynthetic(Guid tenantId) =>
		environment.IsDevelopment() ||
		environment.IsEnvironment("Testing") ||
		(environment.IsStaging() &&
		 Guid.TryParse(configuration["TeacherPerformancePilot:StagingSyntheticTenantId"], out var stagingTenantId) &&
		 stagingTenantId == tenantId);

	public async Task<IQueryable<Employee>> ScopedEmployeesAsync(TeacherPilotActor actor, Guid yearId) =>
		(await employeeScope.BuildScopedEmployeeQueryAsync(actor.Scope, new HrEmployeeScopeOptions { AcademicYearId = yearId }))
			.Where(x => x.TenantId == actor.TenantId && x.EmployeeStatusType == EmployeeStatusType.Active && x.UserId.HasValue);

	public async Task<Guid> RequireStaffAsync(TeacherPilotActor actor, Guid yearId, Guid employeeId)
	{
		var scoped = await ScopedEmployeesAsync(actor, yearId);
		var userId = await queryer.SingleOrDefaultAsync(scoped.Where(x => x.Id == employeeId).Select(x => x.UserId));
		if (!userId.HasValue) throw new AbpAuthorizationException();
		await identities.PrincipalAsync(userId.Value);
		return userId.Value;
	}

	public async Task RequireMentorAsync(TeacherPilotActor actor, Guid yearId, Guid teacherId, Guid mentorId)
	{
		if (teacherId == mentorId) throw new BusinessException(TeacherPilotErrors.InvalidInput);
		var mentorUserId = await RequireStaffAsync(actor, yearId, mentorId);
		if (!actor.Coaching) return;
		await RequireUserActionAsync(mentorUserId, Permissions.GrowthMentor);
		var mentorScope = await scopes.GetUserScopeAsync(mentorUserId);
		await RequireStaffAsync(actor with { Scope = mentorScope }, yearId, teacherId);
	}

	public async Task RequireUserActionAsync(Guid userId, string action)
	{
		if (!await permissions.IsGrantedAsync(await identities.PrincipalAsync(userId), action))
			throw new AbpAuthorizationException();
	}
}
