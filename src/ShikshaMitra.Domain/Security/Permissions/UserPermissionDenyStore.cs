using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.Security.Permissions;

public interface IUserPermissionDenyStore
{
    Task<HashSet<string>> GetDeniedAsync(Guid userId);
    Task LoadForCurrentUnitOfWorkAsync(IReadOnlyCollection<Guid> userIds);
    Task SetDeniedAsync(Guid userId, string permissionName, bool denied);
}

public class UserPermissionDenyStore(
    Lazy<IRepository<UserPermissionDeny, Guid>> writer,
    IAuthenticationReader<UserPermissionDeny> reader,
    IAsyncQueryableExecuter queries,
    ICancellationTokenProvider cancellation,
    ICurrentTenant tenant,
    IGuidGenerator guids,
    IUnitOfWorkManager manager) : IUserPermissionDenyStore, ITransientDependency
{
    private const string CachePrefix = "UserPermissionDenies:";

    public async Task<HashSet<string>> GetDeniedAsync(Guid userId)
    {
        var tenantId = tenant.Id;
        var key = CacheKey(tenantId, userId);
        var items = manager.Current?.Items;
        if (items != null && items.TryGetValue(key, out var cached))
            return (HashSet<string>)cached;

        // A standalone policy check may not have an ambient unit for the projected query.
        using var owned = items == null ? manager.Begin(requiresNew: true, isTransactional: false) : null;
        var names = await queries.ToListAsync((await reader.GetQueryableAsync())
            .Where(row => row.UserId == userId && row.TenantId == tenantId)
            .Select(row => row.PermissionName), cancellation.Token);
        if (owned != null) await owned.CompleteAsync(cancellation.Token);
        var denied = StudentPermissionCompatibility.IncludeCanonicalDenials(names);
        if (items != null) items[key] = denied;
        return denied;
    }


    public async Task LoadForCurrentUnitOfWorkAsync(IReadOnlyCollection<Guid> userIds)
    {
        var items = manager.Current?.Items;
        if (items == null) return;

        var tenantId = tenant.Id;
        var uncached = userIds.Distinct().Where(id => !items.ContainsKey(CacheKey(tenantId, id))).ToArray();
        if (uncached.Length == 0) return;

        var rows = await queries.ToListAsync((await reader.GetQueryableAsync())
            .Where(row => row.TenantId == tenantId && Enumerable.Contains(uncached, row.UserId))
            .Select(row => new { row.UserId, row.PermissionName }), cancellation.Token);
        var names = rows.ToLookup(row => row.UserId, row => row.PermissionName);
        foreach (var id in uncached)
            items[CacheKey(tenantId, id)] = StudentPermissionCompatibility.IncludeCanonicalDenials(names[id]);
    }

    private static string CacheKey(Guid? tenantId, Guid userId) => $"{CachePrefix}{tenantId}:{userId}";

    public async Task SetDeniedAsync(Guid userId, string permissionName, bool denied)
    {
        var repository = writer.Value;
        // An explicit edit of the current capability supersedes its retired overrides.
        // Preserve sibling denials when one retired action now belongs to multiple capabilities.
        var retiredNames = StudentPermissionCompatibility.GetRetiredDenialNames(permissionName);
        if (retiredNames.Length > 0)
        {
            var retiredRows = await repository.GetListAsync(row => row.UserId == userId && row.TenantId == tenant.Id && Enumerable.Contains(retiredNames, row.PermissionName));
            foreach (var retired in retiredRows)
            {
                foreach (var sibling in StudentPermissionCompatibility.GetCanonicalDenialNames(retired.PermissionName).Where(name => name != permissionName))
                    if (!await repository.AnyAsync(row => row.UserId == userId && row.TenantId == tenant.Id && row.PermissionName == sibling))
                        await repository.InsertAsync(new UserPermissionDeny(guids.Create(), tenant.Id, userId, sibling), autoSave: true);
                await repository.DeleteAsync(retired, autoSave: true);
            }
        }
        var row = await repository.FindAsync(row => row.UserId == userId && row.TenantId == tenant.Id && row.PermissionName == permissionName);
        if (denied && row == null)
            await repository.InsertAsync(new UserPermissionDeny(guids.Create(), tenant.Id, userId, permissionName), autoSave: true);
        else if (!denied && row != null)
            await repository.DeleteAsync(row, autoSave: true);
        ClearLocalReuse(manager);
    }

    public static void ClearLocalReuse(IUnitOfWorkManager manager)
    {
        var items = manager.Current?.Items;
        if (items == null) return;
        foreach (var key in items.Keys.Where(key => key.StartsWith(CachePrefix, StringComparison.Ordinal)).ToArray())
            items.Remove(key);
    }
}
