using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms.Dtos;
using Volo.Abp.Domain.Repositories;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class FeeStructureAppService_CollectionPolicy_Tests
{
    private static FeeStructurePatchRequest Patch(string stamp, object changes) => new()
    { RequestId = Guid.NewGuid(), ConcurrencyStamp = stamp, Changes = JsonSerializer.SerializeToElement(changes) };

    [Fact]
    public async Task Structure_Name_Limit_Applies_To_Create_And_Rename_And_Preserves_Legacy_Names()
    {
        using var reviewer = Reviewer();
        using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var newName = new string('N', 61);
        candidate.Name = newName;
        await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate }));

        candidate.Name = new string('N', 60);
        var draft = await _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate });
        await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.PatchAsync(draft.Id, Patch(draft.ConcurrencyStamp, new { name = newName })));

        var repository = GetRequiredService<IRepository<FeeStructure, Guid>>();
        var legacy = await repository.GetAsync(draft.Id);
        var legacyName = new string('L', 80);
        legacy.ChangeName(legacyName);
        await repository.UpdateAsync(legacy, autoSave: true);
        var adjusted = await _feeStructures.PatchAsync(legacy.Id, Patch(legacy.ConcurrencyStamp, new
        {
            feeHeads = new { update = new[] { new { lineId = draft.FeeHeads.Single().Id, amount = 1234m } } }
        }));
        adjusted.Name.ShouldBe(legacyName);
        adjusted.FeeHeads.Single().Amount.ShouldBe(1234m);
    }

    [Fact]
    public async Task Patch_Amount_Preserves_Pins_And_Retry_Does_Not_Overwrite_Later_Changes()
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var draft = await _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate });
        var request = Patch(draft.ConcurrencyStamp, new { feeHeads = new { update = new[] { new { lineId = draft.FeeHeads.Single().Id, amount = 1250.25m } } } });
        var saved = await _feeStructures.PatchAsync(draft.Id, request);
        saved.FeeHeads.Single().Amount.ShouldBe(1250.25m);
        saved.CollectionPolicyVersionId.ShouldBe(draft.CollectionPolicyVersionId);
        saved.FeeHeads.Single().PaymentTermVersionId.ShouldBe(draft.FeeHeads.Single().PaymentTermVersionId);
        var renamed = await _feeStructures.PatchAsync(draft.Id, Patch(saved.ConcurrencyStamp, new { name = "Later edit" }));
        var retry = await _feeStructures.PatchAsync(draft.Id, request);
        retry.Name.ShouldBe("Later edit");
        retry.ConcurrencyStamp.ShouldBe(renamed.ConcurrencyStamp);
        await Should.ThrowAsync<BusinessException>(() => _feeStructures.PatchAsync(draft.Id, Patch(draft.ConcurrencyStamp, new { name = "Stale edit" })));
        request.Changes = JsonSerializer.SerializeToElement(new { name = "Reused key" });
        await Should.ThrowAsync<BusinessException>(() => _feeStructures.PatchAsync(draft.Id, request));
    }

    [Fact]
    public async Task Draft_Revision_Can_Reuse_Its_History_Name_And_Requires_Modified_Fee_Heads()
    {
        using var reviewer = Reviewer();
        using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var draft = await _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate });
        var published = await _feeStructures.PublishAsync(draft.Id, new() { ConcurrencyStamp = draft.ConcurrencyStamp });
        var revision = await _feeStructures.CreateRevisionAsync(published.Id, new() { ConcurrencyStamp = published.ConcurrencyStamp });

        var unchanged = await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.PatchAsync(revision.Id, Patch(revision.ConcurrencyStamp, new { })));
        unchanged.Code.ShouldBe(FeeStructureErrorCodes.UnchangedRevisionFeeHeads);
        var sameName = await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.PatchAsync(revision.Id, Patch(revision.ConcurrencyStamp, new { name = published.Name.ToUpperInvariant() })));
        sameName.Code.ShouldBe(FeeStructureErrorCodes.UnchangedRevisionFeeHeads);
        var publish = await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.PublishAsync(revision.Id, new() { ConcurrencyStamp = revision.ConcurrencyStamp }));
        publish.Code.ShouldBe(FeeStructureErrorCodes.UnchangedRevisionFeeHeads);

        var renameOnly = await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.PatchAsync(revision.Id, Patch(revision.ConcurrencyStamp, new { name = "Revised fees" })));
        renameOnly.Code.ShouldBe(FeeStructureErrorCodes.UnchangedRevisionFeeHeads);

        var candidateEdit = AsRequest(revision);
        candidateEdit.Name = "Revised fees";
        var preview = await _feeStructures.PreviewAsync(new()
        {
            FeeStructureMetadataId = metadata, StandardId = standard,
            StructureId = revision.Id, StandardFeeStructures = candidateEdit,
        });
        preview.Errors.ShouldContain(error => error.Contains("Change at least one fee head"));
        var update = await Should.ThrowAsync<BusinessException>(() => _feeStructures.UpdateAsync(revision.Id, candidateEdit));
        update.Code.ShouldBe(FeeStructureErrorCodes.UnchangedRevisionFeeHeads);

        var roundedToSameAmount = await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.PatchAsync(revision.Id, Patch(revision.ConcurrencyStamp, new
            {
                name = "Revised fees",
                feeHeads = new { update = new[] { new { lineId = revision.FeeHeads.Single().Id, amount = 1000.99m } } }
            })));
        roundedToSameAmount.Code.ShouldBe(FeeStructureErrorCodes.UnchangedRevisionFeeHeads);

        // Simulate an existing draft saved before the fee-head validation was added.
        var repository = GetRequiredService<IRepository<FeeStructure, Guid>>();
        var legacyDraft = await repository.GetAsync(revision.Id);
        legacyDraft.ChangeName("Legacy renamed revision");
        await repository.UpdateAsync(legacyDraft, autoSave: true);
        var legacyPublish = await Should.ThrowAsync<BusinessException>(() =>
            _feeStructures.PublishAsync(revision.Id, new() { ConcurrencyStamp = legacyDraft.ConcurrencyStamp }));
        legacyPublish.Code.ShouldBe(FeeStructureErrorCodes.UnchangedRevisionFeeHeads);

        var renamed = await _feeStructures.PatchAsync(revision.Id, Patch(legacyDraft.ConcurrencyStamp, new
        {
            name = "Revised fees",
            feeHeads = new { update = new[] { new { lineId = revision.FeeHeads.Single().Id, amount = 4321m } } },
        }));
        renamed.Name.ShouldBe("Revised fees");
        renamed.FeeHeads.Single().Amount.ShouldBe(4321m);
        renamed.FeeHeads.Single().Id.ShouldBe(revision.FeeHeads.Single().Id);
        var noOp = await _feeStructures.PatchAsync(renamed.Id, Patch(renamed.ConcurrencyStamp, new { }));
        noOp.ConcurrencyStamp.ShouldBe(renamed.ConcurrencyStamp);
        (await _feeStructures.PublishAsync(renamed.Id, new() { ConcurrencyStamp = renamed.ConcurrencyStamp }))
            .Name.ShouldBe("Revised fees");
    }

    [Theory]
    [InlineData("collection")]
    [InlineData("refund")]
    public async Task Draft_Revision_Can_Publish_With_Only_A_Newer_Attached_Policy_Version(string family)
    {
        using var reviewer = Reviewer();
        using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var year = (await _metadataRepo.GetAsync(metadata)).AcademicYearId!.Value;
        var refunds = GetRequiredService<IRefundPolicyAppService>();
        var refundInput = new CreateUpdateRefundPolicyDto
        {
            AcademicYearId = year, PolicyName = "School Refund", Status = "Active",
            ExpenseCategoryId = await CreateRefundExpenseCategoryAsync(year), AllowedPayoutMethods = ["Cash"]
        };
        var refund = await refunds.CreateAsync(refundInput);
        candidate.RefundPolicyId = refund.Id;
        var draft = await _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate });
        var source = await _feeStructures.PublishAsync(draft.Id, new() { ConcurrencyStamp = draft.ConcurrencyStamp });

        Guid policyId;
        Guid versionId;
        if (family == "collection")
        {
            var collection = await _collectionPolicies.GetAsync(source.CollectionPolicyId!.Value);
            await _collectionPolicies.UpdateAsync(collection.Id, new CreateUpdateCollectionPolicyDto
            {
                AcademicYearId = year, PolicyName = collection.PolicyName, PolicyCode = collection.PolicyCode,
                Status = "Active", IsDefault = collection.IsDefault, ChangeReason = "Enable online collection",
                AllowOnlineCollection = true
            });
            policyId = collection.Id;
            versionId = (await _collectionPolicies.GetAsync(policyId)).CurrentVersionId!.Value;
            versionId.ShouldNotBe(source.CollectionPolicyVersionId!.Value);
        }
        else
        {
            refund = await refunds.GetAsync(refund.Id);
            refundInput.ProcessingTargetDays = 10;
            refundInput.ChangeReason = "Update refund processing target";
            refundInput.ConcurrencyStamp = refund.ConcurrencyStamp;
            refundInput.IsDefault = refund.IsDefault;
            await refunds.UpdateAsync(refund.Id, refundInput);
            policyId = refund.Id;
            versionId = (await refunds.GetAsync(policyId)).CurrentVersionId!.Value;
            versionId.ShouldNotBe(source.RefundPolicyVersionId!.Value);
        }

        var revision = await _feeStructures.CreateRevisionAsync(source.Id, new() { ConcurrencyStamp = source.ConcurrencyStamp });
        revision.CollectionPolicyVersionId.ShouldBe(source.CollectionPolicyVersionId);
        revision.RefundPolicyVersionId.ShouldBe(source.RefundPolicyVersionId);
        var proposed = AsRequest(revision);
        proposed.Name = "Fees with current policy";
        if (family == "collection")
        {
            proposed.CollectionPolicyVersionId = versionId;
            var removalWithUpgrade = await Should.ThrowAsync<BusinessException>(() =>
                _feeStructures.PatchAsync(revision.Id, Patch(revision.ConcurrencyStamp, new
                {
                    name = proposed.Name,
                    policies = new { collection = new { policyId, policyVersionId = versionId }, refund = (object?)null }
                })));
            removalWithUpgrade.Code.ShouldBe(FeeStructureErrorCodes.UnchangedRevisionFeeHeads);
        }
        else
            proposed.RefundPolicyVersionId = versionId;

        var preview = await _feeStructures.PreviewAsync(new()
        {
            FeeStructureMetadataId = metadata, StandardId = standard,
            StructureId = revision.Id, StandardFeeStructures = proposed
        });
        preview.Errors.ShouldBeEmpty();
        var saved = await _feeStructures.PatchAsync(revision.Id, Patch(revision.ConcurrencyStamp, new
        {
            name = proposed.Name,
            policies = new System.Collections.Generic.Dictionary<string, object>
            {
                [family] = new { policyId, policyVersionId = versionId }
            }
        }));
        var published = await _feeStructures.PublishAsync(saved.Id, new() { ConcurrencyStamp = saved.ConcurrencyStamp });
        published.Status.ShouldBe(FeeStructureStatus.Locked);
        published.PreviousRevisionId.ShouldBe(source.Id);
        published.CollectionPolicyVersionId.ShouldBe(proposed.CollectionPolicyVersionId);
        published.RefundPolicyVersionId.ShouldBe(proposed.RefundPolicyVersionId);
        published.ProrationPolicyVersionId.ShouldBe(source.ProrationPolicyVersionId);
        published.FeeHeads.Single().Amount.ShouldBe(source.FeeHeads.Single().Amount);
        published.FeeHeads.Single().PaymentTermVersionId.ShouldBe(source.FeeHeads.Single().PaymentTermVersionId);

        var historical = (await _feeStructures.GetByStandardAsync(standard)).StandardFeeStructures.Single(x => x.Id == source.Id);
        historical.ConcurrencyStamp.ShouldBe(source.ConcurrencyStamp);
        historical.CollectionPolicyVersionId.ShouldBe(source.CollectionPolicyVersionId);
        historical.RefundPolicyVersionId.ShouldBe(source.RefundPolicyVersionId);
    }

    [Fact]
    public async Task Patch_Clear_And_NoOp_Have_Explicit_Semantics()
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var draft = await _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate });
        var noOp = await _feeStructures.PatchAsync(draft.Id, Patch(draft.ConcurrencyStamp, new { name = draft.Name }));
        noOp.ConcurrencyStamp.ShouldBe(draft.ConcurrencyStamp);
        var cleared = await _feeStructures.PatchAsync(draft.Id, Patch(draft.ConcurrencyStamp, new { policies = new { concession = (object?)null } }));
        cleared.ConcessionPolicyId.ShouldBeNull();
        cleared.ConcessionPolicyVersionId.ShouldBeNull();
        cleared.ConcessionApplicableFeeHeadIds.ShouldBeEmpty();
        cleared.CollectionPolicyVersionId.ShouldBe(draft.CollectionPolicyVersionId);
    }

    [Theory]
    [InlineData("{\"policies\":{\"proration\":{\"policyId\":\"00000000-0000-0000-0000-000000000001\",\"policyVersionId\":\"00000000-0000-0000-0000-000000000002\"}}}")]
    [InlineData("{\"receiptBookId\":null}")]
    [InlineData("{\"feeHeads\":{\"update\":[{\"lineId\":\"00000000-0000-0000-0000-000000000001\",\"amount\":1}]}}")]
    [InlineData("{\"policies\":{\"collection\":{\"policyId\":null}}}")]
    [InlineData("{\"feeHeads\":null}")]
    public async Task Malformed_Patch_Is_Rejected_Without_Mutation(string json)
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var draft = await _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate });
        var patch = Patch(draft.ConcurrencyStamp, new { }); patch.Changes = JsonDocument.Parse(json).RootElement.Clone();
        await Should.ThrowAsync<BusinessException>(() => _feeStructures.PatchAsync(draft.Id, patch));
        var saved = (await _feeStructures.GetByStandardAsync(standard)).StandardFeeStructures.Single();
        saved.ConcurrencyStamp.ShouldBe(draft.ConcurrencyStamp);
        saved.FeeHeads.Single().Amount.ShouldBe(draft.FeeHeads.Single().Amount);
    }
    [Fact]
    public async Task Current_Policy_Lookup_Uses_Master_Version_And_Context_Has_No_Catalogs()
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var context = await _feeStructures.GetContextAsync(metadata, standard);
        var properties = JsonSerializer.SerializeToElement(context).EnumerateObject().Select(x => x.Name).ToList();
        properties.ShouldNotContain("ReceiptBooks"); properties.ShouldNotContain("Policies"); properties.ShouldNotContain("Terms");
        var policy = await GetRequiredService<ICollectionPolicyAppService>().GetAsync(candidate.CollectionPolicyId!.Value);
        policy.IsAttachable.ShouldBeTrue(); policy.CurrentVersionId.ShouldNotBeNull();
        var list = await GetRequiredService<ICollectionPolicyAppService>().GetListAsync(new() { AcademicYearId = context.AcademicYearId, Status = "Active" });
        list.Items.Single().CurrentVersionId.ShouldBe(policy.CurrentVersionId);
        list.Items.Single().CurrentVersionNumber.ShouldBe(policy.Version);
    }

    [Fact]
    public async Task Amount_Patch_Preserves_Custom_Override_Identity_And_Legacy_Receipt_Storage()
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var source = (await _feeStructures.GetSettingsAsync(metadata, standard)).Terms.Single().Installments.First();
        candidate.FeeHeads[0].ScheduleMode = ScheduleMode.Customized;
        candidate.FeeHeads[0].InstallmentOverrides = [new ScheduleOverrideDto { SourcePaymentTermInstallmentId = source.SourcePaymentTermInstallmentId, Sequence = source.Sequence, Name = source.Name, DueDate = new(2025, 4, 15) }];
        var draft = await _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate });
        var repo = GetRequiredService<IRepository<FeeStructure, Guid>>();
        var entity = await repo.GetAsync(draft.Id);
        var overrideId = entity.FeeStructureDetails.Single().ScheduleOverrides.Single().Id;
        var legacyBook = (await GetRequiredService<IRepository<ReceiptBook, Guid>>().GetListAsync()).Single().Id;
        entity.SetReceiptBook(legacyBook); await repo.UpdateAsync(entity, autoSave: true);
        draft = (ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos.FeeStructureCreateResponse)await _feeStructures.PatchAsync(draft.Id, Patch(entity.ConcurrencyStamp, new { feeHeads = new { update = new[] { new { lineId = draft.FeeHeads.Single().Id, amount = 2500m } } } }));
        var saved = await repo.GetAsync(draft.Id);
        saved.FeeStructureDetails.Single().ScheduleOverrides.Single().Id.ShouldBe(overrideId);
        saved.ReceiptBookId.ShouldBe(legacyBook);
    }

    [Fact]
    public async Task Stale_New_Policy_Selection_Is_Rejected_While_Existing_Pin_Is_Retained()
    {
        using var reviewer = Reviewer(); using var tenant = _currentTenant.Change(TestTenantId);
        var (metadata, standard, candidate) = await ReadyCandidateAsync();
        var policy = await _collectionPolicies.GetAsync(candidate.CollectionPolicyId!.Value);
        var draft = await _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate });
        await _collectionPolicies.UpdateAsync(policy.Id, new CreateUpdateCollectionPolicyDto {
            AcademicYearId = policy.AcademicYearId, PolicyName = policy.PolicyName, PolicyCode = policy.PolicyCode,
            Status = "Active", IsDefault = policy.IsDefault, ChangeReason = "Update test policy", AllowOnlineCollection = true
        });
        var current = await _collectionPolicies.GetAsync(policy.Id);
        current.CurrentVersionId.ShouldNotBe(policy.CurrentVersionId);
        var updated = await _feeStructures.PatchAsync(draft.Id, Patch(draft.ConcurrencyStamp, new { name = "Retained pin" }));
        updated.CollectionPolicyVersionId.ShouldBe(policy.CurrentVersionId);
        candidate.Name = "New stale selection"; candidate.CollectionPolicyVersionId = policy.CurrentVersionId;
        await Should.ThrowAsync<BusinessException>(() => _feeStructures.CreateAsync(metadata, new() { StandardId = standard, StandardFeeStructures = candidate }));
    }

}
