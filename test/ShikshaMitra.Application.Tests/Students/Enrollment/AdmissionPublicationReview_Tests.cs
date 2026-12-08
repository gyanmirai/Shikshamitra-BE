using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Data;
using Volo.Abp;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Incompatible_offering_blocks_the_entire_stage_publication() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		var original = await _workflowAppService.GetAsync(offering.WorkflowDefinitionId!.Value);
		var draft = await _workflowAppService.CreateNewVersionAsync(original.Id);
		var input = ToUpdateInput(draft);
		input.Stages.Single(stage => stage.IsTerminalStage).Name = "Admission decision v2";
		draft = await _workflowAppService.UpdateAsync(draft.Id, input);
		await CreateCampusScopedImpactOfferingAsync(offering, original.Id, "BLOCKED");
		var unpublished = await _formAppService.CreateAsync(new() { Name = "Unpublished inquiry", Purpose = AdmissionFormPurpose.Inquiry });
		await WithUnitOfWorkAsync(async () =>
		{
			var broken = await _offeringRepository.GetAsync(row => row.WorkflowDefinitionId == original.Id && row.Id != offering.Id);
			broken.ConfigureReferences(original.Id, unpublished.Id, offering.ApplicationFormDefinitionId);
			await _offeringRepository.UpdateAsync(broken, true);
		});
		var review = await _workflowAppService.GetPublicationImpactAsync(draft.Id);
		review.Offerings.Count.ShouldBe(2);
		review.Offerings.Single(row => row.Id == offering.Id).BlockingReasons.ShouldBeEmpty();
		review.Offerings.Single(row => row.Id != offering.Id).BlockingReasons.ShouldNotBeEmpty();
		await Should.ThrowAsync<BusinessException>(() => _workflowAppService.ApplyVersionAsync(draft.Id,
			new() { ConcurrencyStamp = review.ConcurrencyStamp, ReviewToken = review.ReviewToken }));
		(await _workflowAppService.GetAsync(draft.Id)).Status.ShouldBe(AdmissionWorkflowStatus.Draft);
		(await _workflowAppService.GetAsync(original.Id)).Status.ShouldBe(AdmissionWorkflowStatus.Published);
		await WithUnitOfWorkAsync(async () => (await _offeringRepository.GetAsync(offering.Id)).WorkflowDefinitionId.ShouldBe(original.Id));
	});

	[Fact]
	public Task Stale_form_draft_cannot_replace_a_newer_published_family_member() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		var draft = await _formAppService.CreateNewVersionAsync(offering.ApplicationFormDefinitionId!.Value);
		var review = await _formAppService.GetPublicationImpactAsync(draft.Id);
		// Model pre-existing data from an older client that published a later family member.
		await WithUnitOfWorkAsync(async () =>
		{
			var newer = new AdmissionFormDefinition(Guid.NewGuid(), TestTenantId, draft.Name, draft.Code,
				draft.LayoutType, draft.Version + 1, draft.ParentVersionId, purpose: draft.Purpose);
			newer.Publish(TestUserId);
			await _formRepository.InsertAsync(newer, true);
		});
		var refreshed = await _formAppService.GetPublicationImpactAsync(draft.Id);
		refreshed.BlockingReasons.ShouldContain(reason => reason.Contains("newer form version"));
		var direct = await Should.ThrowAsync<BusinessException>(() => _formAppService.PublishAsync(draft.Id, review.ConcurrencyStamp));
		direct.Code.ShouldBe(AdmissionFormErrorCodes.InvalidDefinition);
		direct.Data["Errors"].ShouldBeOfType<string>().ShouldContain("newer form version");
		await Should.ThrowAsync<BusinessException>(() => _formAppService.ApplyVersionAsync(draft.Id,
			new() { ReviewToken = review.ReviewToken, ConcurrencyStamp = review.ConcurrencyStamp }));
		await Should.ThrowAsync<BusinessException>(() => _formAppService.ApplyVersionAsync(draft.Id,
			new() { ReviewToken = refreshed.ReviewToken, ConcurrencyStamp = refreshed.ConcurrencyStamp }));
		(await _formAppService.GetAsync(draft.Id)).Status.ShouldBe(AdmissionFormStatus.Draft);
		await WithUnitOfWorkAsync(async () => (await _offeringRepository.GetAsync(offering.Id)).ApplicationFormDefinitionId.ShouldBe(offering.ApplicationFormDefinitionId));
	});

	[Fact]
	public Task A_removed_eligibility_question_blocks_even_an_inactive_offering() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		var originalId = offering.ApplicationFormDefinitionId!.Value;
		var offeringService = GetRequiredService<IAdmissionOfferingAppService>();
		var current = await offeringService.GetAsync(offering.Id);
		// Existing published workflows may contain a retired Eligibility stage that the editor no longer creates.
		await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<AdmissionWorkflowStageDefinition, Guid>>().InsertAsync(
			new AdmissionWorkflowStageDefinition(Guid.NewGuid(), offering.WorkflowDefinitionId!.Value, "ELIGIBILITY", "Check eligibility",
				AdmissionWorkflowStageType.Eligibility, 20, true, false, null,
				EligibilityPolicyJson([new { code = "NOTES", name = "Previous school notes", kind = "application",
					formDefinitionId = originalId, conditionJson = System.Text.Json.JsonSerializer.Serialize(new { field = "application.LEARNING_NOTES", @operator = "Equals", value = "Eligible" }) }])), true));
		await offeringService.DeactivateAsync(current.Id, current.ConcurrencyStamp);
		var draft = await _formAppService.CreateNewVersionAsync(originalId);
		var before = await _formAppService.GetPublicationImpactAsync(draft.Id);
		before.Offerings.Single(row => row.Id == current.Id).BlockingReasons.ShouldNotContain(reason => reason.Contains("Previous school notes"));
		var edit = System.Text.Json.JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(System.Text.Json.JsonSerializer.Serialize(draft))!;
		foreach (var section in edit.Sections) section.Fields.RemoveAll(field => field.Code == "LEARNING_NOTES");
		draft = await _formAppService.UpdateAsync(draft.Id, edit);
		var review = await _formAppService.GetPublicationImpactAsync(draft.Id);
		review.Offerings.Single(row => row.Id == current.Id).BlockingReasons.ShouldContain(reason => reason.Contains("Previous school notes"));
		await Should.ThrowAsync<BusinessException>(() => _formAppService.ApplyVersionAsync(draft.Id,
			new() { ReviewToken = review.ReviewToken, ConcurrencyStamp = review.ConcurrencyStamp }));
		(await offeringService.GetAsync(current.Id)).ApplicationFormDefinitionId.ShouldBe(originalId);
	});

	private async Task<AdmissionFormDto> ApplyFormVersionAsync(Guid id)
	{
		var review = await _formAppService.GetPublicationImpactAsync(id);
		review.BlockingReasons.ShouldBeEmpty();
		foreach (var offering in review.Offerings) offering.BlockingReasons.ShouldBeEmpty();
		return await _formAppService.ApplyVersionAsync(id, new() { ReviewToken = review.ReviewToken, ConcurrencyStamp = review.ConcurrencyStamp });
	}

	[Fact]
	public Task Publishing_a_reviewed_registration_version_updates_the_offering_once() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		var forms = GetRequiredService<IAdmissionFormAppService>();
		var additional = await WithUnitOfWorkAsync(async () =>
		{
			var standard = new Standard(Guid.NewGuid(), TestTenantId, "Parallel class", 7, offering.StageId, null);
			await _standardRepository.InsertAsync(standard, true);
			var second = new AdmissionOffering(Guid.NewGuid(), TestTenantId, offering.AdmissionCycleId, null,
				offering.BoardId, offering.MediumId, offering.StageId, standard.Id, "PARALLEL", true, null, null);
			second.ConfigureReferences(offering.WorkflowDefinitionId, offering.InquiryFormDefinitionId, offering.ApplicationFormDefinitionId);
			second.Deactivate();
			return await _offeringRepository.InsertAsync(second, true);
		});
		var unrelated = await CreateOptionalIntakeOfferingAsync();
		await WithUnitOfWorkAsync(async () =>
		{
			var repository = GetRequiredService<IRepository<AdmissionInquiry, Guid>>();
			foreach (var hasDamagedPin in new[] { false, true })
			{
				var legacy = new AdmissionInquiry(Guid.NewGuid(), TestTenantId, $"LEGACY-{Guid.NewGuid():N}", offering.AdmissionCycleId,
					offering.Id, "Legacy saved inquiry", "9876543210", null, AdmissionInquirySource.Manual, null);
				if (hasDamagedPin) legacy.SetProperty(AdmissionIntakeVersions.PinProperty, "{damaged");
				await repository.InsertAsync(legacy, true);
			}
		});
		var first = await CreateApplicantAsync("First cohort");
		await StartFixtureApplicationAsync(first.Id, offering.Id);
		var draft = await forms.CreateNewVersionAsync(offering.ApplicationFormDefinitionId!.Value);
		await WithUnitOfWorkAsync(async () =>
		{
			var form = await _formRepository.GetAsync(draft.Id);
			form.UpdateDetails(form.Name, form.Code, form.LayoutType, "Collect additional information", form.FieldsPerRow, form.Purpose);
			await _formRepository.UpdateAsync(form, true);
		});
		var review = await forms.GetPublicationImpactAsync(draft.Id);
		review.Offerings.Select(row => row.Id).OrderBy(id => id).ShouldBe(new[] { offering.Id, additional.Id }.OrderBy(id => id));
		using (_principalAccessor.Change(ProfilePrincipal(Guid.NewGuid())))
		{
			var restricted = await forms.GetPublicationImpactAsync(draft.Id);
			restricted.Offerings.ShouldBeEmpty();
			restricted.BlockingReasons.ShouldNotBeEmpty();
			restricted.ReviewToken.ShouldBeEmpty();
			await Should.ThrowAsync<BusinessException>(() => forms.ApplyVersionAsync(draft.Id,
				new() { ReviewToken = review.ReviewToken, ConcurrencyStamp = review.ConcurrencyStamp }));
		}
		review.Changes.ShouldContain(change => change.After == "Collect additional information");
		var beforeSwitch = review.Offerings.Single(row => row.Id == offering.Id).VersionCounts;
		beforeSwitch.Single(row => row.Version == 1).InquiryCount.ShouldBe(2);
		beforeSwitch.Single(row => row.Version == null).InquiryCount.ShouldBe(1);
		var request = new ApplyAdmissionVersionDto { ConcurrencyStamp = review.ConcurrencyStamp, ReviewToken = review.ReviewToken };
		var bypass = await Should.ThrowAsync<BusinessException>(() => forms.PublishAsync(draft.Id, review.ConcurrencyStamp));
		bypass.Code.ShouldBe(AdmissionErrorCodes.OfferingConfigurationLocked);
		var stale = await Should.ThrowAsync<BusinessException>(() => forms.ApplyVersionAsync(draft.Id,
			new() { ReviewToken = "outdated-review", ConcurrencyStamp = review.ConcurrencyStamp }));
		stale.Code.ShouldBe(AdmissionErrorCodes.OfferingConcurrencyConflict);
		(await forms.GetAsync(draft.Id)).Status.ShouldBe(AdmissionFormStatus.Draft);
		var published = await forms.ApplyVersionAsync(draft.Id, request);
		published.Status.ShouldBe(AdmissionFormStatus.Published);
		(await forms.ApplyVersionAsync(draft.Id, request)).Id.ShouldBe(draft.Id);
		var second = await CreateApplicantAsync("Second cohort");
		await StartFixtureApplicationAsync(second.Id, offering.Id);
		var third = await forms.CreateNewVersionAsync(offering.ApplicationFormDefinitionId.Value);
		var next = await forms.GetPublicationImpactAsync(third.Id);
		next.PreviousVersionId.ShouldBe(draft.Id);
		next.Changes.ShouldContain(change => change.Before == "Collect additional information");
		var cohorts = next.Offerings.Single(row => row.Id == offering.Id).VersionCounts;
		cohorts.Select(row => row.Version).ShouldBe(new int?[] { 1, 2, null });
		cohorts.Single(row => row.Version == null).InquiryCount.ShouldBe(1);
		cohorts.Single(row => row.Version == 1).InquiryCount.ShouldBe(2);
		cohorts.Single(row => row.Version == 2).InquiryCount.ShouldBe(1);
		foreach (var row in cohorts.Where(row => row.Version.HasValue))
		{
			row.InProgressCount.ShouldBe(1);
			row.FinalizedCount.ShouldBe(0);
		}
		var inquiryDraft = await forms.CreateNewVersionAsync(offering.InquiryFormDefinitionId!.Value);
		var inquiryReview = await forms.GetPublicationImpactAsync(inquiryDraft.Id);
		var inquiryCohort = inquiryReview.Offerings.Single(row => row.Id == offering.Id).VersionCounts.Single(row => row.Version.HasValue);
		inquiryCohort.Version.ShouldBe(1);
		inquiryCohort.InProgressCount.ShouldBe(2);
		inquiryCohort.InquiryCount.ShouldBe(3);
		await WithUnitOfWorkAsync(async () =>
		{
			var stored = await _offeringRepository.GetAsync(offering.Id);
			stored.ApplicationFormDefinitionId.ShouldBe(draft.Id);
			stored.WorkflowDefinitionId.ShouldBe(offering.WorkflowDefinitionId);
			stored.IsActive.ShouldBe(offering.IsActive);
			var inactive = await _offeringRepository.GetAsync(additional.Id);
			inactive.IsActive.ShouldBeFalse();
			inactive.ApplicationFormDefinitionId.ShouldBe(draft.Id);
			(await _offeringRepository.GetAsync(unrelated.Id)).ApplicationFormDefinitionId.ShouldBe(unrelated.ApplicationFormDefinitionId);
		});
	});
}
