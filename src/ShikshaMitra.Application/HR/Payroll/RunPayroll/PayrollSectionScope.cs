using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollSectionScope(
	IRepository<EducationMediumStage, Guid> stages,
	IRepository<IdentityRole, Guid> roles,
	IRepository<IdentityUser, Guid> users,
	IUserScopeService scopes,
	HrEmployeeScopeQueryService employees,
	HrUserScopeAccessService stageAccess,
	HrMediumStageScopeReader stageScopes,
	IAsyncQueryableExecuter queries,
	ICurrentTenant tenant) : ITransientDependency
{
	public async Task<PayrollSectionOptionsDto> GetOptionsAsync()
	{
		var stageOptions = await GetStageOptionsAsync(await stages.GetQueryableAsync());
		var roleOptions = await queries.ToListAsync((await roles.GetQueryableAsync())
			.Where(role => role.TenantId == tenant.Id)
			.OrderBy(role => role.Name).ThenBy(role => role.Id)
			.Select(role => new PayrollSectionOptionDto(role.Id, role.Name)));
		return new PayrollSectionOptionsDto(stageOptions, roleOptions);
	}

	internal async Task<PayrollSectionOptionDto[]> GetReviewSectionsAsync(Guid[] ids) =>
		await GetStageOptionsAsync((await stages.GetQueryableAsync()).Where(stage => Enumerable.Contains(ids, stage.Id)));

	private async Task<PayrollSectionOptionDto[]> GetStageOptionsAsync(IQueryable<EducationMediumStage> query)
	{
		var stageRows = await queries.ToListAsync(query
			.Where(stage => stage.TenantId == tenant.Id &&
				stage.EducationMedium.TenantId == tenant.Id &&
				stage.EducationMedium.EducationBoard.TenantId == tenant.Id &&
				stage.EducationMedium.EducationBoard.AcademicYear.TenantId == tenant.Id)
			.Select(stage => new
			{
				stage.Id,
				stage.Name,
				Medium = stage.EducationMedium.Name,
				// The board's display properties are unmapped. Selecting them loads its entire academic hierarchy.
				stage.EducationMedium.EducationBoard.Type,
				stage.EducationMedium.EducationBoard.ExtraProperties,
				stage.EducationMedium.EducationBoard.AcademicYearId,
				Year = stage.EducationMedium.EducationBoard.AcademicYear.Name
			}));
		return stageRows.Select(row =>
		{
			row.ExtraProperties.TryGetValue("CustomName", out var custom);
			var board = custom?.ToString() ?? EducationBoardNames.DisplayName(row.Type);
			return new PayrollSectionOptionDto(row.Id, $"{row.Name} ({row.Medium}, {board}, {row.Year})")
				{ AcademicYearId = row.AcademicYearId };
		}).OrderBy(x => x.Name).ThenBy(x => x.Id).ToArray();
	}

	public async Task<(string? StageName, string? RoleName)> GetRouteNamesAsync(Guid stageId, Guid roleId) =>
		((await stages.FindAsync(stage => stage.Id == stageId && stage.TenantId == tenant.Id))?.Name,
			(await roles.FindAsync(role => role.Id == roleId && role.TenantId == tenant.Id))?.Name);

	internal async Task<PayrollSubmissionLabels> GetLabelsAsync(IReadOnlyList<PayrollSubmission> batches)
	{
		var stageIds = batches.Where(x => x.StageId.HasValue).Select(x => x.StageId!.Value).Distinct().ToArray();
		var roleIds = batches.Where(x => x.ReviewerRoleId.HasValue).Select(x => x.ReviewerRoleId!.Value).Distinct().ToArray();
		var userIds = batches.Where(x => x.ResolvedByUserId.HasValue).Select(x => x.ResolvedByUserId!.Value).Distinct().ToArray();
		var stageRows = stageIds.Length == 0 ? [] : await queries.ToListAsync((await stages.GetQueryableAsync())
			.Where(x => x.TenantId == tenant.Id && Enumerable.Contains(stageIds, x.Id)).Select(x => new { x.Id, x.Name }));
		var roleRows = roleIds.Length == 0 ? [] : await queries.ToListAsync((await roles.GetQueryableAsync())
			.Where(x => x.TenantId == tenant.Id && Enumerable.Contains(roleIds, x.Id)).Select(x => new { x.Id, x.Name }));
		return new(stageRows.ToDictionary(x => x.Id, x => x.Name),
			roleRows.ToDictionary(x => x.Id, x => x.Name), await GetUserNamesAsync(userIds));
	}

	public async Task<string?> GetUserNameAsync(Guid userId) =>
		(await GetUserNamesAsync([userId])).GetValueOrDefault(userId);

	internal async Task<Dictionary<Guid, string>> GetUserNamesAsync(Guid[] userIds)
	{
		if (userIds.Length == 0) return [];
		var accounts = await queries.ToListAsync((await users.GetQueryableAsync())
			.Where(user => user.TenantId == tenant.Id && Enumerable.Contains(userIds, user.Id))
			.Select(user => new { user.Id, user.Name, user.Surname, user.UserName }));
		return accounts.ToDictionary(user => user.Id, user =>
		{
			var fullName = $"{user.Name} {user.Surname}".Trim();
			return fullName.Length > 0 ? fullName : user.UserName;
		});
	}

	public async Task<Guid[]> GetRoleIdsAsync(Guid userId)
	{
		var matching = (await users.GetQueryableAsync())
			.Where(user => user.Id == userId && user.TenantId == tenant.Id && user.IsActive)
			.SelectMany(user => user.Roles).Select(link => link.RoleId);
		return (await queries.ToListAsync((await roles.GetQueryableAsync())
			.Where(role => role.TenantId == tenant.Id && matching.Contains(role.Id))
			.Select(role => role.Id))).ToArray();
	}

	public async Task<IQueryable<IdentityUser>> GetRoleMembersAsync(Guid roleId)
	{
		var roleIds = (await roles.GetQueryableAsync())
			.Where(role => role.TenantId == tenant.Id && role.Id == roleId).Select(role => role.Id);
		return (await users.GetQueryableAsync())
			.Where(user => user.TenantId == tenant.Id && user.IsActive &&
				user.Roles.Any(link => roleIds.Contains(link.RoleId)));
	}

	public async Task<List<PayrollSectionAssignmentOptionDto>> GetAssignmentOptionsAsync(Guid actor, IReadOnlyCollection<Guid> employeeIds,
		Guid academicYearId, IReadOnlyList<PayrollSectionRouteDto> routes)
	{
		var assigned = await employees.BuildEmployeeStageLookupAsync(employeeIds, academicYearId);
		var configured = routes.Select(route => route.StageId).ToHashSet();
		var ambiguous = assigned.Select(pair => (EmployeeId: pair.Key, Stages: pair.Value.Where(configured.Contains).ToHashSet()))
			.Where(item => item.Stages.Count > 1).OrderBy(item => item.EmployeeId).ToArray();
		if (ambiguous.Length == 0) return [];

		var scope = await scopes.GetUserScopeAsync(actor);
		if (scope.TenantId != tenant.Id) throw new AbpAuthorizationException();
		var visibleIds = ambiguous.SelectMany(item => item.Stages).ToHashSet();
		if (!HrUserScopeAccess.HasHrWideAccess(scope))
			visibleIds.IntersectWith(await stageAccess.ResolveAccessibleStageIdsAsync(scope));
		var ids = visibleIds.ToArray();
		var options = await GetStageOptionsAsync((await stages.GetQueryableAsync()).Where(stage => Enumerable.Contains(ids, stage.Id)));
		var result = new List<PayrollSectionAssignmentOptionDto>();
		foreach (var item in ambiguous)
		{
			var choices = options.Where(stage => item.Stages.Contains(stage.Id)).ToArray();
			if (choices.Length == 0) throw new AbpAuthorizationException();
			result.Add(new(item.EmployeeId, choices));
		}
		return result;
	}

	public async Task<Dictionary<Guid, Guid>> ResolveRoutesAsync(IReadOnlyCollection<Guid> employeeIds,
		Guid? academicYearId, IReadOnlyList<PayrollSectionRouteDto> routes,
		IReadOnlyDictionary<Guid, Guid>? assignments = null, IReadOnlySet<Guid>? nonTeaching = null)
	{
		if (!academicYearId.HasValue) throw new BusinessException("PAYROLL_SECTION_ACADEMIC_YEAR_REQUIRED");
		var configured = routes.Select(route => route.StageId).ToHashSet();
		var employeeStages = await employees.BuildEmployeeStageLookupAsync(employeeIds, academicYearId);
		var result = new Dictionary<Guid, Guid>();
		foreach (var employeeId in employeeIds)
		{
			var stagesForEmployee = employeeStages.GetValueOrDefault(employeeId) ?? [];
			var matches = stagesForEmployee.Where(configured.Contains).ToArray();
			if (assignments != null && assignments.TryGetValue(employeeId, out var chosen))
			{
				if (matches.Length < 2 || !Enumerable.Contains(matches, chosen))
					throw new BusinessException("PAYROLL_SECTION_ROUTE_INVALID").WithData("employeeId", employeeId);
				result.Add(employeeId, chosen);
			}
			else if (matches.Length == 1) result.Add(employeeId, matches[0]);
			else if (stagesForEmployee.Count == 0 && nonTeaching?.Contains(employeeId) == true) result.Add(employeeId, Guid.Empty);
			else throw new BusinessException(matches.Length == 0
				? "PAYROLL_SECTION_ROUTE_MISSING" : "PAYROLL_SECTION_ROUTE_AMBIGUOUS").WithData("employeeId", employeeId);
		}
		if (assignments != null && assignments.Keys.Any(id => !result.ContainsKey(id)))
			throw new BusinessException("PAYROLL_SECTION_ROUTE_INVALID");
		return result;
	}

	public async Task<HrMediumStageScope?> FindStageAsync(Guid stageId) =>
		(await stageScopes.GetByStageIdsAsync([stageId])).GetValueOrDefault(stageId);

	public async Task<bool> CoversAsync(Guid userId, HrMediumStageScope stage, IReadOnlyCollection<Guid> employeeIds)
	{
		var scope = await scopes.GetUserScopeAsync(userId);
		if (scope.TenantId != tenant.Id || !await stageAccess.CanAccessEmployeeStageAsync(scope, stage.StageId)) return false;
		if (employeeIds.Count == 0) return true;
		var ids = employeeIds.Distinct().ToArray();
		return await queries.CountAsync(await EmployeeIdsAsync(userId, stage, ids, scope)) == ids.Length;
	}

	internal async Task<HashSet<Guid>> CoveredEmployeesAsync(Guid userId, HrMediumStageScope stage, Guid[] ids)
	{
		var scope = await scopes.GetUserScopeAsync(userId);
		if (scope.TenantId != tenant.Id || !await stageAccess.CanAccessEmployeeStageAsync(scope, stage.StageId)) return [];
		return (await queries.ToListAsync(await EmployeeIdsAsync(userId, stage, ids, scope))).ToHashSet();
	}

	private async Task<IQueryable<Guid>> EmployeeIdsAsync(Guid userId, HrMediumStageScope stage, Guid[] ids, UserScopeContext scope)
	{
		var employeesInStage = await employees.BuildScopedEmployeeQueryAsync(scope,
			new HrEmployeeScopeOptions { EducationMediumStageId = stage.StageId });
		return employeesInStage.Where(employee =>
			employee.TenantId == tenant.Id && employee.UserId != userId && Enumerable.Contains(ids, employee.Id))
			.Select(employee => employee.Id);
	}
}

internal sealed record PayrollSubmissionLabels(Dictionary<Guid, string> Stages,
	Dictionary<Guid, string> Roles, Dictionary<Guid, string> Users);
