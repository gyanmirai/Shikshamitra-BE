using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class FeeStructureAppService
{
    private const string ReplacementBaseName = "SetupVersionReplacementBaseName";

    internal async Task<List<FeeStructure>> GetCurrentPublishedUsesAsync(IEnumerable<FeeStructure> uses)
    {
        var published = uses.Where(row => row.IsLocked).DistinctBy(row => row.Id).ToList();
        var replaced = await PublishedFeeStructureSelection.GetReplacedIdsAsync(feeStructureRepository,
            published.Select(row => row.Id).ToArray());
        return published.Where(row => !replaced.Contains(row.Id))
            .OrderBy(row => row.StandardId).ThenBy(row => row.RevisionRootId).ThenBy(row => row.Id).ToList();
    }

    internal async Task ApplyPublishedVersionUseAsync(Guid structureId, Action<StandardFeeStructureRequest> apply, string reason)
    {
        await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add);
        if (string.IsNullOrWhiteSpace(reason))
            throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration)
                .WithData("Errors", new[] { "Enter a reason for applying the new setup version." });
        var changeReason = reason.Trim();

        // Acquire class locks before revision locks. Callers process a batch in class order.
        FeeStructure source;
        using (feeStructureRepository.DisableTracking())
        {
            var beforeLock = await GetScopedAsync(structureId);
            await revisionLock.AcquireClassDefaultAsync(beforeLock.StandardId);
            await revisionLock.AcquireAsync(beforeLock.RevisionRootId);
            source = await GetScopedAsync(structureId);
        }
        if (!source.IsLocked || source.TenantId != CurrentTenant.Id ||
            (await PublishedFeeStructureSelection.GetReplacedIdsAsync(feeStructureRepository, [source.Id])).Contains(source.Id))
            throw new BusinessException(FeeStructureErrorCodes.ConcurrencyConflict);

        int revisionNumber;
        using (dataFilter.Disable<ISoftDelete>())
        {
            var revisions = (await feeStructureRepository.GetQueryableAsync())
                .Where(row => row.RevisionRootId == source.RevisionRootId).Select(row => row.RevisionNumber);
            revisionNumber = (await AsyncExecuter.MaxAsync(revisions)) + 1;
        }

        var baseName = source.GetProperty<string>(ReplacementBaseName) ?? source.Name;
        var name = await ChooseReplacementNameAsync(source.StandardId, baseName, revisionNumber);
        var candidate = ToRequest(source);
        // Concession selection belongs to concession requests; cloned revisions do not retain the retired attachment.
        candidate.ConcessionPolicyId = null;
        candidate.ConcessionPolicyVersionId = null;
        apply(candidate);
        candidate.Name = name;
        var review = await ValidateCandidateAsync(source.FeeStructureMetadataId, source.StandardId, candidate, source, true);
        ThrowIfInvalid(review);
        await CheckAttachmentsAsync(candidate, source);
        await EnsureUniqueNameAsync(source.StandardId, candidate.Name);

        var classDefault = await ClassDefaults.FindAsync(source.StandardId);
        var effectiveDefaultId = await ReadEffectiveDefaultIdAsync(source.StandardId, classDefault?.FeeStructureId);
        var moveDefault = effectiveDefaultId == source.Id;
        var replacement = new FeeStructure(GuidGenerator.Create(), source.TenantId, source.FeeStructureMetadataId, source.StandardId, name);
        replacement.SetRevision(source, revisionNumber);
        await EnsureRevisionFeeHeadsChangedAsync(replacement, candidate);
        foreach (var head in candidate.FeeHeads)
            head.Id = null;
        ApplyCandidate(replacement, candidate);
        review.Candidate = ToRequest(replacement);
        replacement.SetProperty("PublicationReview", JsonSerializer.Serialize(review));
        replacement.SetProperty(PublishedFeeStructureSelection.ReplacementReason, changeReason);
        replacement.SetProperty(ReplacementBaseName, baseName);
        replacement.Lock();
        await feeStructureRepository.InsertAsync(replacement, autoSave: true);

        if (moveDefault)
            await SaveClassDefaultAsync(classDefault, replacement);
        var metadata = await GetMetadataReferenceAsync(source.FeeStructureMetadataId);
        await LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(metadata.AcademicYearId,
            "fee_structure", replacement.Id, replacement.Name, FinanceAuditActions.Create,
            "Published a replacement fee structure with the new setup version.", reason: changeReason,
            context: new
            {
                source.StandardId, source.RevisionRootId, source.FeeStructureMetadataId,
                ClassDefaultMoved = moveDefault,
                Previous = ReadSetupPins(source), Current = ReadSetupPins(replacement)
            });
    }

    private static object ReadSetupPins(FeeStructure structure) => new
    {
        structure.Id, structure.RevisionNumber, structure.CollectionPolicyId, structure.CollectionPolicyVersionId,
        structure.RefundPolicyId, structure.RefundPolicyVersionId, structure.ProrationPolicyId,
        ProrationPolicyVersionId = structure.GetExplicitProrationPolicyVersionId(),
        PaymentTerms = structure.FeeStructureDetails.OrderBy(head => head.FeeHeadId)
            .Select(head => new { head.FeeHeadId, head.PaymentTermId, head.PaymentTermVersionId }).ToArray()
    };

    private async Task<string> ChooseReplacementNameAsync(Guid standardId, string baseName, int revisionNumber)
    {
        var names = (await feeStructureRepository.GetQueryableAsync()).Where(row => row.StandardId == standardId)
            .Select(row => row.NormalizedName);
        var existing = (await AsyncExecuter.ToListAsync(names)).ToHashSet();
        var revisionSuffix = $" Revision {revisionNumber}";
        for (var attempt = 1; ; attempt++)
        {
            var suffix = attempt == 1 ? revisionSuffix : $"{revisionSuffix} {attempt}";
            var maxPrefixLength = MaxNewStructureNameLength - suffix.Length;
            var name = $"{baseName[..Math.Min(baseName.Length, maxPrefixLength)].TrimEnd()}{suffix}";
            if (!existing.Contains(name.ToUpperInvariant()))
                return name;
        }
    }
}
