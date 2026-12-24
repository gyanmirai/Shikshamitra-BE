using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShikshaMitra.Seeders;
using Volo.Abp.Domain.Services;
using Volo.Abp.Uow;

namespace ShikshaMitra.Security.UserScope;

/// <summary>Resolves current database authority with reuse limited to one unit of work.</summary>
public class UserScopeService(
    IUserScopeResolutionRepository repository,
    IUnitOfWorkManager unitOfWorkManager,
    ILogger<UserScopeService> logger,
    IOptions<UserScopeOptions> options) : DomainService, IUserScopeService
{
    internal const string LocalCacheKey = "ShikshaMitra.Security.Scope.UnitOfWork";
    private const string AssignedScopeCacheKey = "ShikshaMitra.Security.AssignedScope.UnitOfWork";

    public async Task<UserScopeContext> GetAssignedAcademicScopeAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tenantId = CurrentTenant.Id;
        var key = (tenantId, userId);
        var local = GetLocalCache(AssignedScopeCacheKey);
        if (local?.TryGetValue(key, out var cached) == true) return cached;
        var scope = new UserScopeContext { UserId = userId, TenantId = tenantId };
        if (tenantId.HasValue)
        {
            var roles = await repository.GetRoleNamesAsync(userId, cancellationToken);
            if (roles != null)
            {
                scope.IsAdmin = IsAdministrator(roles);
                if (!scope.IsAdmin)
                {
                    var assignments = await repository.GetAssignmentsAsync([userId], cancellationToken);
                    scope = UserScopeContext.CreateEffective(userId, tenantId,
                        assignments.Where(assignment => !AcademicPermissionUserScopeSyncer.IsDerivedScope(assignment)));
                }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (local != null) local[key] = scope;
        return scope;
    }

    public async Task<UserScopeContext> GetUserScopeAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = (CurrentTenant.Id, userId);
        var local = GetLocalCache();
        if (local?.TryGetValue(key, out var cached) == true) return cached;
        var watch = Stopwatch.StartNew();
        var roles = await repository.GetRoleNamesAsync(userId, cancellationToken);
        var identityMs = watch.Elapsed.TotalMilliseconds;
        var result = new UserScopeContext { UserId = userId, TenantId = CurrentTenant.Id };
        // Deleted, missing and foreign-tenant identities must never inherit assignments.
        if (roles != null)
        {
            result.IsAdmin = IsAdministrator(roles);
            if (!result.IsAdmin)
            {
                var hierarchy = await repository.GetReportingHierarchyAsync(cancellationToken);
                var population = ResolveReportingUsers(userId, hierarchy);
                var hierarchyMs = watch.Elapsed.TotalMilliseconds - identityMs;
                var assignments = await repository.GetAssignmentsAsync(population, cancellationToken);
                result = UserScopeContext.CreateEffective(userId, CurrentTenant.Id, assignments);
                logger.LogDebug("ScopeResolution IdentityMs={IdentityMs} ReportingMs={ReportingMs} TotalMs={TotalMs} Population={Population}",
                    identityMs, hierarchyMs, watch.Elapsed.TotalMilliseconds, population.Count);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        // No distributed cache. Failures and cancellations never become reusable authority.
        if (local != null) local[key] = result;
        return result;
    }

    public async Task<IReadOnlyDictionary<Guid, UserScopeContext>> GetUserScopesAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ids = userIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        var results = new Dictionary<Guid, UserScopeContext>(ids.Length);
        var local = GetLocalCache();
        var unresolved = new List<Guid>();
        foreach (var id in ids)
        {
            if (local?.TryGetValue((CurrentTenant.Id, id), out var cached) == true)
                results[id] = cached;
            else
                unresolved.Add(id);
        }
        if (unresolved.Count == 0) return results;
		// Readiness applies to requested actors, not their reporting populations.
		// A manager may still inherit the scope of a disabled-login subordinate.
		var activeRows = await repository.GetActiveUserIdsAsync(unresolved, cancellationToken);
		cancellationToken.ThrowIfCancellationRequested();
		var activeRootIds = activeRows.ToHashSet();
		foreach (var id in unresolved.Where(id => !activeRootIds.Contains(id)))
		{
			cancellationToken.ThrowIfCancellationRequested();
			var denied = new UserScopeContext { UserId = id, TenantId = CurrentTenant.Id };
			results[id] = denied;
			if (local != null) local[(CurrentTenant.Id, id)] = denied;
		}
		unresolved = unresolved.Where(activeRootIds.Contains).ToList();
		if (unresolved.Count == 0) return results;

        // Resolve the reporting tree and roles once for the entire candidate page.
        var hierarchy = await repository.GetReportingHierarchyAsync(cancellationToken);
        var managersByUser = hierarchy.Where(employee => employee.UserId.HasValue).ToLookup(employee => employee.UserId!.Value);
        var reportees = hierarchy.Where(employee => employee.ReportingManagerId.HasValue)
            .ToLookup(employee => employee.ReportingManagerId!.Value);
        var populations = unresolved.ToDictionary(id => id,
            id => ResolveReportingUsers(id, managersByUser[id].FirstOrDefault(), reportees));
        var populationIds = populations.Values.SelectMany(population => population).Distinct().ToArray();
        var rolesByUser = await repository.GetRoleNamesByUserIdsAsync(populationIds, cancellationToken);
        var nonAdminIds = unresolved.Where(id =>
            rolesByUser.TryGetValue(id, out var roles) && !IsAdministrator(roles)).ToArray();
        var assignmentIds = nonAdminIds.SelectMany(id => populations[id]).Distinct().ToArray();
        var assignments = assignmentIds.Length == 0
            ? new List<UserScopeAssignment>()
            : await repository.GetAssignmentsAsync(assignmentIds, cancellationToken);

        foreach (var id in unresolved)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scope = new UserScopeContext { UserId = id, TenantId = CurrentTenant.Id };
            if (rolesByUser.TryGetValue(id, out var roles))
            {
                if (IsAdministrator(roles))
                    scope.IsAdmin = true;
                else
                {
                    var population = populations[id];
                    var roleNames = population.Where(rolesByUser.ContainsKey)
                        .SelectMany(userId => rolesByUser[userId]).ToHashSet(StringComparer.Ordinal);
                    scope = UserScopeContext.CreateEffective(id, CurrentTenant.Id, assignments.Where(assignment =>
                        (assignment.UserId.HasValue && population.Contains(assignment.UserId.Value)) ||
                        (assignment.RoleName != null && roleNames.Contains(assignment.RoleName))));
                }
            }
            results[id] = scope;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (local != null)
            foreach (var id in unresolved)
                local[(CurrentTenant.Id, id)] = results[id];
        return results;
    }

    public async Task<bool> IsAdminUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var roles = await repository.GetRoleNamesAsync(userId, cancellationToken);
        return roles != null && IsAdministrator(roles);
    }

    private bool IsAdministrator(List<string> roles) =>
        options.Value.AdminRoles.Any(role => roles.Contains(role, StringComparer.OrdinalIgnoreCase));

    public static HashSet<Guid> ResolveReportingUsers(Guid userId, List<ScopeReportingEmployee> employees)
    {
        var manager = employees.FirstOrDefault(employee => employee.UserId == userId);
        var reportees = employees.Where(employee => employee.ReportingManagerId.HasValue)
            .ToLookup(employee => employee.ReportingManagerId!.Value);
        return ResolveReportingUsers(userId, manager, reportees);
    }

    private static HashSet<Guid> ResolveReportingUsers(Guid userId, ScopeReportingEmployee? manager,
        ILookup<Guid, ScopeReportingEmployee> reportees)
    {
        var result = new HashSet<Guid> { userId };
        if (manager == null) return result;
        var visited = new HashSet<Guid> { manager.Id };
        var pending = new Queue<Guid>();
        pending.Enqueue(manager.Id);
        while (pending.TryDequeue(out var current))
        {
            foreach (var reportee in reportees[current])
            {
                if (!visited.Add(reportee.Id)) continue;
                pending.Enqueue(reportee.Id);
                if (reportee.UserId.HasValue) result.Add(reportee.UserId.Value);
            }
        }
        return result;
    }

    private Dictionary<(Guid? TenantId, Guid UserId), UserScopeContext>? GetLocalCache(string cacheKey = LocalCacheKey)
    {
        var uow = unitOfWorkManager.Current;
        if (uow == null) return null;
        if (!uow.Items.TryGetValue(cacheKey, out var value))
        {
            value = new Dictionary<(Guid?, Guid), UserScopeContext>();
            uow.Items[cacheKey] = value;
        }
        return (Dictionary<(Guid?, Guid), UserScopeContext>)value;
    }

    // Public names retained. Clear all local subjects to include reporting ancestors.
    public Task InvalidateUserScopeCacheAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        ClearLocalReuse(unitOfWorkManager);
        return Task.CompletedTask;
    }

    public Task InvalidateRoleScopeCacheAsync(string roleName, CancellationToken cancellationToken = default)
    {
        ClearLocalReuse(unitOfWorkManager);
        return Task.CompletedTask;
    }

    internal static void ClearLocalReuse(IUnitOfWorkManager manager)
    {
        for (var uow = manager.Current; uow != null; uow = uow.Outer)
        {
            uow.Items.Remove(LocalCacheKey);
            uow.Items.Remove(AssignedScopeCacheKey);
            uow.Items.Remove(ReportingManagerAccessService.CacheKey);
        }
    }
}

