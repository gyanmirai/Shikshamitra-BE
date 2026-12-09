using System;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Finance.FeeStructureAssignment;

[Collection(FinanceReceiptApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Finance)]
public sealed class CommonCollectionLateFeeApi_Tests(FinanceReceiptApiTestFactory factory)
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Common_Late_Fee_Persists_Across_Heads_Months_Partial_Payments_And_Repeated_Reads()
	{
		await new StudentFeeAssignmentApi_Tests(factory).VerifyCommonLateFeeBrowserScenarioAsync();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Policy_Version_Choices_Preserve_History_And_Revise_Eligible_Uses()
	{
		var scenario = await new StudentFeeAssignmentApi_Tests(factory).SeedCommonLateFeeBrowserScenarioAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var client = factory.CreateClient();
		var url = $"/api/finance/collection-policies/{scenario.PolicyId}";
		var original = await client.GetFromJsonAsync<CollectionPolicyDto>(url);
		original.ShouldNotBeNull();
		original.CurrentVersionId.ShouldNotBeNull();
		var draftId = Guid.NewGuid();
		var legacyDraftId = Guid.NewGuid();
		string? originalDraftStamp;
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var structures = services.GetRequiredService<IRepository<FeeStructure, Guid>>();
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		using (var seed = units.Begin(requiresNew: true))
		{
			var published = await structures.GetAsync(scenario.StructureId);
			var draft = new FeeStructure(draftId, tenantId, published.FeeStructureMetadataId,
				published.StandardId, $"Draft {draftId:N}");
			draft.AttachCollectionPolicy(scenario.PolicyId, original.CurrentVersionId);
			var legacyDraft = new FeeStructure(legacyDraftId, tenantId, published.FeeStructureMetadataId,
				published.StandardId, $"Legacy {legacyDraftId:N}");
			legacyDraft.AttachCollectionPolicy(scenario.PolicyId);
			await structures.InsertAsync(draft);
			await structures.InsertAsync(legacyDraft);
			await seed.CompleteAsync();
			originalDraftStamp = draft.ConcurrencyStamp;
		}

		var impact = await client.GetFromJsonAsync<FinancePolicyVersionImpactDto>($"{url}/version-impact");
		impact.ShouldNotBeNull();
		impact.DraftFeeStructureCount.ShouldBe(1);
		impact.PublishedFeeStructureCount.ShouldBe(1);
		impact.EligiblePublishedFeeStructureCount.ShouldBe(1);
		impact.ProtectedDraftCount.ShouldBe(1);
		impact.CanUpdateDraftUses.ShouldBeTrue();
		impact.CanUpdateExistingUses.ShouldBeTrue();

		var update = new CreateUpdateCollectionPolicyDto
		{
			AcademicYearId = original.AcademicYearId,
			PolicyName = original.PolicyName,
			PolicyCode = original.PolicyCode,
			Status = original.Status,
			IsDefault = original.IsDefault,
			EnableLateFee = true,
			LateFeeType = "Flat",
			FlatAmount = 125,
			LateFeeIncomeCategoryId = scenario.IncomeCategoryId,
			Description = "Save for future use",
			ExpectedPolicyVersion = original.Version
		};
		(await client.PutAsJsonAsync(url, update)).EnsureSuccessStatusCode();
		using (var verify = units.Begin(requiresNew: true))
		{
			(await structures.GetAsync(draftId)).CollectionPolicyVersionId.ShouldBe(original.CurrentVersionId);
			await verify.CompleteAsync();
		}

		update.Description = "Update draft uses";
		update.ExpectedPolicyVersion++;
		update.UpdateDraftUses = true;
		update.ExpectedDraftUseCount = impact.DraftFeeStructureCount + 1;
		(await client.PutAsJsonAsync(url, update)).IsSuccessStatusCode.ShouldBeFalse();
		(await client.GetFromJsonAsync<CollectionPolicyDto>(url))!.Version.ShouldBe(original.Version + 1);
		update.ExpectedDraftUseCount = impact.DraftFeeStructureCount;
		(await client.PutAsJsonAsync(url, update)).EnsureSuccessStatusCode();
		var latest = await client.GetFromJsonAsync<CollectionPolicyDto>(url);
		latest.ShouldNotBeNull();
		latest.Version.ShouldBe(original.Version + 2);
		latest.CurrentVersionId.ShouldNotBe(original.CurrentVersionId);
		using (var verify = units.Begin(requiresNew: true))
		{
			var draft = await structures.GetAsync(draftId);
			draft.CollectionPolicyVersionId.ShouldBe(latest.CurrentVersionId);
			draft.ConcurrencyStamp.ShouldNotBe(originalDraftStamp);
			(await structures.GetAsync(legacyDraftId)).CollectionPolicyVersionId.ShouldBeNull();
			(await structures.GetAsync(scenario.StructureId)).CollectionPolicyVersionId.ShouldBe(original.CurrentVersionId);
			var assignment = await services.GetRequiredService<IRepository<StudentFeeStructure, Guid>>()
				.GetAsync(x => x.StudentId == scenario.StudentId && x.FeeStructureStandardId == scenario.StructureId);
			assignment.CollectionPolicyVersionId.ShouldBe(original.CurrentVersionId);
			var audit = await services.GetRequiredService<IRepository<FinanceAuditEvent, Guid>>()
				.GetAsync(x => x.EntityId == draftId && x.EntityType == "fee_structure");
			var auditContext = audit.ContextJson;
			auditContext.ShouldNotBeNull();
			auditContext.ShouldContain(original.CurrentVersionId.Value.ToString());
			auditContext.ShouldContain(latest.CurrentVersionId!.Value.ToString());
			await verify.CompleteAsync();
		}

		update.Description = "Update existing uses";
		update.ExpectedPolicyVersion = latest.Version;
		update.UpdateDraftUses = false;
		update.UpdateExistingUses = true;
		update.ExpectedPublishedUseCount = impact.EligiblePublishedFeeStructureCount;
		(await client.PutAsJsonAsync(url, update)).IsSuccessStatusCode.ShouldBeFalse();
		update.ExistingUsesChangeReason = "Use the reviewed collection policy for future assignments.";
		update.ExpectedPublishedUseCount++;
		(await client.PutAsJsonAsync(url, update)).IsSuccessStatusCode.ShouldBeFalse();
		(await client.GetFromJsonAsync<CollectionPolicyDto>(url))!.Version.ShouldBe(latest.Version);
		update.ExpectedPublishedUseCount = impact.EligiblePublishedFeeStructureCount;
		(await client.PutAsJsonAsync(url, update)).EnsureSuccessStatusCode();

		var adopted = await client.GetFromJsonAsync<CollectionPolicyDto>(url);
		adopted.ShouldNotBeNull();
		adopted.Version.ShouldBe(latest.Version + 1);
		using (var verify = units.Begin(requiresNew: true))
		{
			var published = await structures.GetAsync(scenario.StructureId);
			var successor = await structures.GetAsync(x => x.PreviousRevisionId == published.Id);
			successor.IsLocked.ShouldBeTrue();
			successor.CollectionPolicyVersionId.ShouldBe(adopted.CurrentVersionId);
			successor.ProrationPolicyVersionId.ShouldBe(published.ProrationPolicyVersionId);
			published.CollectionPolicyVersionId.ShouldBe(original.CurrentVersionId);
			(await structures.GetAsync(draftId)).CollectionPolicyVersionId.ShouldBe(adopted.CurrentVersionId);
			var assignment = await services.GetRequiredService<IRepository<StudentFeeStructure, Guid>>()
				.GetAsync(x => x.StudentId == scenario.StudentId && x.FeeStructureStandardId == published.Id);
			assignment.CollectionPolicyVersionId.ShouldBe(original.CurrentVersionId);
			await verify.CompleteAsync();
		}
		var after = await client.GetFromJsonAsync<FinancePolicyVersionImpactDto>($"{url}/version-impact");
		after.ShouldNotBeNull();
		after.PublishedFeeStructureCount.ShouldBe(2);
		after.EligiblePublishedFeeStructureCount.ShouldBe(1);
	}
}
