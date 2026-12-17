using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.Groups;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Communication;

public class GroupAudienceReferences(
    IGroupRepository groups,
    IRepository<CommunicationCampaign, Guid> campaigns,
    ICommunicationSettingsLock settingsLock,
    IDataFilter<ISoftDelete> softDelete,
    IAsyncQueryableExecuter queries) : ITransientDependency
{
    public Task LockAsync(Guid? tenantId) => tenantId is Guid tenant
        ? settingsLock.AcquireAsync(tenant, "audience-groups")
        : Task.CompletedTask;

    public async Task RequireAvailableAsync(Guid? tenantId, Guid? academicYearId, IReadOnlyCollection<Guid> groupIds)
    {
        if (groupIds.Count == 0) return;

        await LockAsync(tenantId);
        var ids = groupIds.Distinct().ToArray();
        var query = await groups.GetQueryableAsync();
        var found = await queries.CountAsync(query.Where(group => group.TenantId == tenantId
            && (!academicYearId.HasValue || group.AcademicYearId == academicYearId)
            && Enumerable.Contains(ids, group.Id)));
        if (found != ids.Length)
            throw new UserFriendlyException("An audience group is unavailable. Choose an available group and try again.");
    }

    public async Task<HashSet<Guid>> FindUsedAsync(Guid? tenantId, Guid academicYearId, Guid[] groupIds)
    {
        var used = new HashSet<Guid>();
        if (groupIds.Length == 0) return used;

        var keys = groupIds.Select(id => id.ToString("D")).ToArray();
        var candidates = groupIds.ToHashSet();
        // Keep references from soft-deleted campaigns while those campaigns remain in history.
        using (softDelete.Disable())
        {
            var campaignQuery = await campaigns.GetQueryableAsync();
            var documents = await queries.ToListAsync(campaignQuery.Where(row => row.TenantId == tenantId
                && (row.AcademicYearId == academicYearId || row.AcademicYearId == null)
                && keys.Any(key => row.AudienceDefinitionJson.ToLower().Contains(key)))
                .Select(row => row.AudienceDefinitionJson));
            foreach (var json in documents)
            {
                using var document = JsonDocument.Parse(json);
                AddGroups(document.RootElement, candidates, used);
            }
        }

        if (used.Count == candidates.Count) return used;

        var details = await groups.GetScheduleAudienceDocumentsAsync(tenantId, academicYearId, keys);
        foreach (var json in details)
        {
            using var document = JsonDocument.Parse(json);
            var state = document.RootElement;
            if (state.TryGetProperty("Form", out var form)) AddGroups(form, candidates, used);
            if (state.TryGetProperty("Exceptions", out var exceptions) && exceptions.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in exceptions.EnumerateObject())
                    if (entry.Value.TryGetProperty("Form", out var occurrence)) AddGroups(occurrence, candidates, used);
            }
        }

        return used;
    }

    private static void AddGroups(JsonElement audience, HashSet<Guid> candidates, HashSet<Guid> used)
    {
        if (audience.ValueKind != JsonValueKind.Object) return;
        if (!audience.TryGetProperty("groupIds", out var ids) && !audience.TryGetProperty("GroupIds", out ids)) return;
        if (ids.ValueKind != JsonValueKind.Array) return;

        foreach (var id in ids.EnumerateArray())
            if (id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var groupId) && candidates.Contains(groupId))
                used.Add(groupId);
    }
}
