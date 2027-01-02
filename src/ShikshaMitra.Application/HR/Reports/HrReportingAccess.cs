using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Audit;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;

namespace ShikshaMitra.HR.Reports;

public class HrReportingAccess(IPermissionChecker permissions, IRepository<IdentityUser, Guid> users, IAsyncQueryableExecuter executor, IRepository<IdentityRole, Guid> roles, ICurrentTenant tenant, IAbpLazyServiceProvider services) : ITransientDependency
{
	public async Task<ClaimsPrincipal> PrincipalAsync(Guid userId)
	{
		if (!tenant.Id.HasValue) throw new AbpAuthorizationException("Reports require a school workspace.");
		// Resolve live membership for each decision without loading claims, tokens or other user details.
		var school = tenant.Id;
		var user = await executor.FirstOrDefaultAsync((await users.GetQueryableAsync())
			.Where(x => x.Id == userId && x.TenantId == school && x.IsActive)
			.Select(x => new { x.UserName, RoleIds = x.Roles.Select(role => role.RoleId).ToArray() }))
			?? throw new AbpAuthorizationException();
		var roleIds = user.RoleIds;
		var names = roleIds.Length == 0 ? [] : await executor.ToListAsync((await roles.GetQueryableAsync())
			.Where(role => Enumerable.Contains(roleIds, role.Id)).Select(role => role.Name));
		return CreatePrincipal(userId, user.UserName, school, names);
	}

	internal async Task EnsureExportAsync(Guid userId)
	{
		if (!await permissions.IsGrantedAsync(await PrincipalAsync(userId), ShikshaMitraSubmodulePermissions.HR.Reports.Export))
			throw new AbpAuthorizationException();
	}

	internal static ClaimsPrincipal CreatePrincipal(Guid userId, string userName, Guid? tenantId, IEnumerable<string> roleNames)
	{
		var claims = new List<Claim> { new(AbpClaimTypes.UserId, userId.ToString()), new(AbpClaimTypes.UserName, userName) };
		if (tenantId.HasValue) claims.Add(new(AbpClaimTypes.TenantId, tenantId.Value.ToString()));
		claims.AddRange(roleNames.Select(name => new Claim(AbpClaimTypes.Role, name)));
		return new ClaimsPrincipal(new ClaimsIdentity(claims, "Reporting", AbpClaimTypes.UserName, AbpClaimTypes.Role));
	}
	internal async Task<string[]> ReportAuditTypesAsync(Guid userId, bool schoolWide)
	{
		var auditAccess = services.LazyGetRequiredService<HrAuditTrailAccessService>();
		var allowed = await auditAccess.AllowedTypesAsync(schoolWide, await PrincipalAsync(userId));
		return schoolWide ? allowed : allowed.Where(type => type == "policy_assignment").ToArray();
	}

	internal async Task EnsureAuditScopeAsync(HrReportRun run, HrReportExportScopeSnapshot snapshot, bool generating = false)
	{
		if (run.DataSource != "policies") return;
		var captured = snapshot.AuditEntityTypes ?? throw new AbpAuthorizationException();
		var current = await ReportAuditTypesAsync(run.OwnerUserId, snapshot.HasTenantWideAccess);
		if (captured.Except(current).Any() || (generating && current.Except(captured).Any()))
			throw new AbpAuthorizationException("Audit permissions changed. Generate a new report.");
	}

	public async Task<bool> CanReadAsync(string dataset, Guid userId)
	{
		var principal = await PrincipalAsync(userId);
		if (!await permissions.IsGrantedAsync(principal, ShikshaMitraSubmodulePermissions.HR.Reports.View)) return false;
		var permission = DatasetPermission(dataset);
		return !string.IsNullOrEmpty(permission) && await permissions.IsGrantedAsync(principal, permission);
	}

	private static string DatasetPermission(string dataset) => dataset switch
	{
		"employee" => ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View,
		"attendance" => ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View,
		"leave" or "leave_balances" => ShikshaMitraSubmodulePermissions.HR.LeaveManagement_LeaveCenter.View,
		"payroll_statement" or "payroll_register" or "payroll_pf" or "payroll_esi" or "payroll_pt" or "payroll" => ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View,
		"policies" => ShikshaMitraSubmodulePermissions.HR.Policies.View,
		_ => ""
	};

	// Resolve live membership once for this catalogue decision only. Downloads and later
	// requests must still authorize against the then-current school and role assignments.
	internal async Task<(HashSet<string> Allowed, bool Confidential)> ReadCatalogueAccessAsync(
		Guid userId, IEnumerable<HrReportDatasetDto> datasets)
	{
		var principal = await PrincipalAsync(userId);
		var byDataset = datasets.ToDictionary(d => d.Id, d => DatasetPermission(d.Id));
		var view = ShikshaMitraSubmodulePermissions.HR.Reports.View;
		var confidential = ShikshaMitraSubmodulePermissions.HR.PerformanceManagement.ViewConfidentialOutcome;
		var names = byDataset.Values.Where(name => name.Length > 0).Append(view).Append(confidential).Distinct().ToArray();
		var grants = (await permissions.IsGrantedAsync(principal, names)).Result;
		bool Granted(string name) => grants.TryGetValue(name, out var grant) && grant == PermissionGrantResult.Granted;
		if (!Granted(view)) return (new(), false);
		return (byDataset.Where(pair => Granted(pair.Value)).Select(pair => pair.Key).ToHashSet(), Granted(confidential));
	}

	public async Task EnsureAsync(string dataset, Guid userId)
	{
		if (!await CanReadAsync(dataset, userId)) throw new AbpAuthorizationException("Report dataset access denied.");
	}
	public async Task<bool> CanReadConfidentialAsync(Guid userId)
	{
		var principal = await PrincipalAsync(userId);
		return await permissions.IsGrantedAsync(principal, ShikshaMitraSubmodulePermissions.HR.PerformanceManagement.ViewConfidentialOutcome);
	}
	public async Task EnsureDesignAsync(HrReportDesignDto definition, Guid userId)
	{
		await EnsureAsync(definition.DataSource, userId);
		if (definition.DataSource != "performance") return;
		if (UsesConfidentialOutcome(definition) && !await CanReadConfidentialAsync(userId)) throw new AbpAuthorizationException("Confidential review outcome access is required.");
	}
	public static bool UsesConfidentialOutcome(HrReportDesignDto definition)
	{
		var fields = definition.Columns.Select(x => x.Field).Concat(definition.Groups).Concat(definition.Sorts.Select(x => x.Field))
			.Concat(definition.Summaries.Select(x => x.Field)).Concat(definition.Filters.Conditions.Select(x => x.Field))
			.Concat(definition.Filters.Groups.SelectMany(x => x.Conditions).Select(x => x.Field)).Append(definition.Chart?.ValueField ?? "").Append(definition.Chart?.CategoryField ?? "");
		return fields.Any(x => x is "finalScore" or "finalRating");
	}
}
