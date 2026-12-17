using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Finance.Fees.Settings;

internal static class PublishedFeeStructureSelection
{
    internal const string ReplacementReason = "SetupVersionReplacementReason";

    internal static bool SameNamedSeries(FeeStructure earlier, FeeStructure later) =>
        earlier.RevisionRootId == later.RevisionRootId && earlier.NormalizedName == later.NormalizedName;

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
        var replaced = children.Where(row => !string.IsNullOrWhiteSpace(row.GetProperty<string>(ReplacementReason)))
            .Select(row => row.PreviousRevisionId!.Value)
            .ToHashSet();
        var published = (await repository.GetQueryableAsync()).Where(row => row.IsLocked);
        var older = await repository.AsyncExecuter.ToListAsync(published
            .Where(row => Enumerable.Contains(sourceIds, row.Id) && published.Any(next =>
                next.RevisionRootId == row.RevisionRootId && next.NormalizedName == row.NormalizedName &&
                next.RevisionNumber > row.RevisionNumber))
            .Select(row => row.Id));
        replaced.UnionWith(older);
        return replaced;
    }
}
