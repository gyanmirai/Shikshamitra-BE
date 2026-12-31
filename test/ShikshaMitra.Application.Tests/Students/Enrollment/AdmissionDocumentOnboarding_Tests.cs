using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Onboarding_physical_original_check_preserves_online_evidence_and_clears_the_filtered_worklist() =>
		RunCertificationScenarioAsync(async () =>
		{
			var requirement = new AdmissionDocumentRequirement
			{
				Code = "CERTIFICATE", Name = "Certificate", RequirePhysicalOriginal = true
			};
			var fixture = await CreateOnboardingDocumentFixtureAsync(HandoffPolicy(requirement));
			// This document-first fixture has no Form stage. Seed a submitted applicant for the
			// decision and then exercise finalization, activation and original checking through the services.
			await WithUnitOfWorkAsync(async () =>
			{
				var submitted = await _applicationRepository.GetAsync(fixture.Application.Id);
				if (submitted.Status == AdmissionApplicationStatus.Draft) submitted.Submit();
				await _applicationRepository.UpdateAsync(submitted, autoSave: true);
			});
			var evidence = await AddHandoffEvidenceAsync(fixture, requirement);
			var application = await CompleteOnboardingDecisionAsync(fixture.Application.Id);
			var finalized = await FinalizeAsync(application, true, "physical-original-check");
			var documents = GetRequiredService<IOnboardingWorkflowDocumentsAppService>();
			var onboarding = GetRequiredService<IStudentOnboardingAppService>();
			var input = new StudentOnboardingListInput
			{
				StandardId = fixture.Offering.StandardId,
				EnteredToday = true,
				PhysicalOriginalsPending = true,
				MaxResultCount = 1
			};

			var beforeReceipt = (await documents.GetAsync(finalized.OnboardingCaseId)).Single();
			var pending = beforeReceipt.Requirements.Single();
			pending.PhysicalOriginalRequired.ShouldBeTrue();
			pending.PhysicalOriginalCheckedAt.ShouldBeNull();
			pending.Status.ShouldBe("accepted");
			pending.CanRecordPhysicalReceipt.ShouldBeTrue();
			var received = await documents.RecordPhysicalReceiptAsync(finalized.OnboardingCaseId, fixture.StageId,
				requirement.Code, new() { ConcurrencyStamp = beforeReceipt.ConcurrencyStamp });
			var receivedRequirement = received.Requirements.Single();
			receivedRequirement.PhysicalReceipt.ShouldNotBeNull();
			receivedRequirement.PhysicalReceipt!.ReceivedBy.ShouldBe(TestUserId);
			receivedRequirement.CanRecordPhysicalReceipt.ShouldBeFalse();
			receivedRequirement.Status.ShouldBe("accepted");
			var receivedAgain = (await documents.GetAsync(finalized.OnboardingCaseId)).Single();
			receivedAgain.Requirements.Single().PhysicalOriginalCheckedAt.ShouldBeNull();
			receivedAgain.Requirements.Single().PhysicalReceipt.ShouldBe(receivedRequirement.PhysicalReceipt);
			var replay = await documents.RecordPhysicalReceiptAsync(finalized.OnboardingCaseId, fixture.StageId,
				requirement.Code, new() { ConcurrencyStamp = receivedAgain.ConcurrencyStamp });
			replay.Requirements.Single().PhysicalReceipt.ShouldBe(receivedRequirement.PhysicalReceipt);
			var queue = await onboarding.GetListAsync(input);
			queue.Items.Single().PhysicalOriginalsPendingCount.ShouldBe(1);
			queue.TotalCount.ShouldBe(1);

			(await Should.ThrowAsync<BusinessException>(() =>
				documents.CheckPhysicalOriginalAsync(finalized.OnboardingCaseId, fixture.StageId, "WRONG_CODE")))
				.Code.ShouldBe(AdmissionDocumentErrorCodes.InvalidState);
			var applicant = await WithUnitOfWorkAsync(() => _applicantRepository.GetAsync(application.ApplicantId));
			var setup = await PrepareAutomaticRegressionCaseAsync(
				new(applicant, fixture.Offering, application, null), true, "physical-original-check",
				existingCaseId: finalized.OnboardingCaseId);
			var active = await onboarding.ActivateAsync(setup.Id,
				new() { ConcurrencyStamp = setup.ConcurrencyStamp, IdempotencyKey = "physical-original-activate" });
			active.StudentEnrollmentId.ShouldNotBeNull();
			var activeDocuments = (await documents.GetAsync(active.Id)).Single();
			activeDocuments.Requirements.Single().CanRecordPhysicalReceipt.ShouldBeFalse();
			await Should.ThrowAsync<BusinessException>(() => documents.RecordPhysicalReceiptAsync(active.Id,
				fixture.StageId, requirement.Code, new() { ConcurrencyStamp = activeDocuments.ConcurrencyStamp }));
			(await onboarding.GetListAsync(input)).TotalCount.ShouldBe(1);
			(await documents.GetAsync(active.Id)).Single().Requirements.Single().CanCheckPhysicalOriginal.ShouldBeTrue();

			await documents.CheckPhysicalOriginalAsync(finalized.OnboardingCaseId, fixture.StageId, requirement.Code);
			var checkedOnce = (await documents.GetAsync(finalized.OnboardingCaseId)).Single().Requirements.Single();
			await documents.CheckPhysicalOriginalAsync(finalized.OnboardingCaseId, fixture.StageId, requirement.Code);
			var checkedAgain = (await documents.GetAsync(finalized.OnboardingCaseId)).Single().Requirements.Single();
			checkedOnce.PhysicalOriginalCheckedAt.ShouldNotBeNull();
			checkedAgain.PhysicalOriginalCheckedAt.ShouldBe(checkedOnce.PhysicalOriginalCheckedAt);
			checkedAgain.PhysicalOriginalCheckedBy.ShouldBe(TestUserId);
			checkedAgain.Evidence.Single().Id.ShouldBe(evidence.Id);
			checkedAgain.Status.ShouldBe("accepted");
			(await onboarding.GetListAsync(input)).TotalCount.ShouldBe(0);
		});

	[Theory]
	[InlineData("upload", true)]
	[InlineData("both", true)]
	[InlineData("original", true)]
	[InlineData("waiver", false)]
	[InlineData("custom", true)]
	public Task Document_handoff_accepted_workflow_evidence_satisfies_frozen_onboarding_requirements_without_waivers(string mode, bool ready) =>
		RunCertificationScenarioAsync(async () =>
		{
			var type = await CreateHandoffDocumentTypeAsync();
			var requirement = new AdmissionDocumentRequirement
			{
				Code = "CERTIFICATE", Name = "Certificate", DocumentTypeId = mode == "custom" ? null : type.Id,
				CollectionMode = mode is "waiver" or "custom" ? "upload" : mode
			};
			var fixture = await CreateOnboardingDocumentFixtureAsync(HandoffPolicy(requirement));
			var kind = mode is "original" or "both" ? "original" : mode == "waiver" ? "waiver" : "upload";
			await AddHandoffEvidenceAsync(fixture, requirement, kind: kind);
			var application = await CompleteOnboardingDecisionAsync(fixture.Application.Id);
			var cycle = await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(fixture.Offering.AdmissionCycleId));
            await ConfigureOfferingReadinessAsync(fixture.Offering, cycle.AcademicYearId);
            var finalized = await FinalizeAsync(application, true, $"document-readiness-{mode}");
			var reader = GetRequiredService<AdmissionStudentEvidenceReader>();
			(await WithUnitOfWorkAsync(() => reader.GetAcceptedUploadDocumentTypeIdsAsync(finalized.StudentId)))
				.Contains(type.Id).ShouldBe(mode is "upload" or "both");
			var onboarding = GetRequiredService<IStudentOnboardingAppService>();
			var current = await onboarding.GetAsync(finalized.OnboardingCaseId);
			var refreshed = await onboarding.RefreshReadinessAsync(current.Id, current.ConcurrencyStamp);
			refreshed.Steps.Single(item => item.Key == StudentOnboardingStepKeys.Documents).Status
				.ShouldBe(ready ? StudentOnboardingStepStatus.Completed : StudentOnboardingStepStatus.Blocked);
		});

	[Theory]
	[InlineData(null)]
	[InlineData("rejected")]
	public Task Document_handoff_readiness_does_not_reuse_an_older_accepted_revision(string? latestDecision) =>
		RunCertificationScenarioAsync(async () =>
		{
			var type = await CreateHandoffDocumentTypeAsync();
			var requirement = new AdmissionDocumentRequirement { Code = "BIRTH", Name = "Birth certificate", DocumentTypeId = type.Id };
			var fixture = await CreateDocumentHandoffFixtureAsync(HandoffPolicy(requirement));
			await AddHandoffEvidenceAsync(fixture, requirement);
			var application = await CompleteDocumentHandoffApplicationAsync(fixture);
			var finalized = await FinalizeAsync(application, true, "document-readiness-latest");
			// A legacy/imported later revision must not let an older acceptance satisfy current readiness.
			var newer = await AddHandoffEvidenceAsync(fixture, requirement, version: 2, decision: latestDecision);
			await WithUnitOfWorkAsync(async () =>
			{
				var repository = GetRequiredService<IRepository<AdmissionDocumentEvidence, Guid>>();
				var stored = await repository.GetAsync(newer.Id);
				stored.LinkToStudent(finalized.StudentId, TestUserId, DateTime.UtcNow);
				await repository.UpdateAsync(stored, autoSave: true);
			});
			(await WithUnitOfWorkAsync(() => GetRequiredService<AdmissionStudentEvidenceReader>()
				.GetAcceptedUploadDocumentTypeIdsAsync(finalized.StudentId))).ShouldBeEmpty();
		});

	[Fact]
	public Task Document_handoff_preserves_finalization_for_legacy_workflows_without_managed_documents() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateCertificationFixtureAsync("LegacyDocuments");
			var result = await FinalizeAsync(fixture.Application, true, "legacy-document-finalization");
			result.Application.Status.ShouldBe(AdmissionApplicationStatus.AdmissionFinalized);
			(await GetRequiredService<IStudentAdmissionEvidenceAppService>().GetListAsync(result.StudentId)).ShouldBeEmpty();
			(await WithUnitOfWorkAsync(() => GetRequiredService<AdmissionStudentEvidenceReader>()
				.GetAcceptedUploadDocumentTypeIdsAsync(result.StudentId))).ShouldBeEmpty();
		});
}
