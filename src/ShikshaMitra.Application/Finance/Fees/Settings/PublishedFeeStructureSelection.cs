using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.Settings;

internal static class PublishedFeeStructureSelection
{
    internal const string ReplacementReason = "SetupVersionReplacementReason";

    internal static Guid? ResolveClassDefault(
        Guid? selectedId, IEnumerable<Guid> oldestFirst, HashSet<Guid> replacedIds)
    {
        Guid? fallback = null;
        foreach (var id in oldestFirst)
        {
            if (replacedIds.Contains(id)) continue;
            if (id == selectedId) return id;
            fallback ??= id;
        }
        return fallback;
    }

    internal static async Task<HashSet<Guid>> GetReplacedIdsAsync(
        IRepository<FeeStructure, Guid> repository, Guid[] sourceIds)
    {
        if (sourceIds.Length == 0) return [];
        var children = await repository.GetListAsync(row => row.IsLocked && row.PreviousRevisionId.HasValue &&
            Enumerable.Contains(sourceIds, row.PreviousRevisionId.Value));
        return children.Where(row => !string.IsNullOrWhiteSpace(row.GetProperty<string>(ReplacementReason)))
            .Select(row => row.PreviousRevisionId!.Value)
            .ToHashSet();
    }
}
