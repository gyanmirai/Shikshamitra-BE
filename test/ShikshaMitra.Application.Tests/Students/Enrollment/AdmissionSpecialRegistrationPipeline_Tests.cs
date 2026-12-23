using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Pipeline_stage_counts_match_owner_list_before_and_after_decision() =>
		RunCertificationScenarioAsync(async () =>
		{
			var offering = await CreateSpecialRegistrationOfferingAsync(AdmissionTrack.Rte, AdmissionEntryMode.DirectRegistration);
			var input = SpecialRegistrationInput(offering.Id);
			input.ApplicantDateOfBirth = new DateTime(2015, 12, 5);
			var application = await _applicationAppService.StartDirectRegistrationAsync(input);
			var filter = new AdmissionPipelineListInput { AdmissionOfferingId = offering.Id };
			var reader = GetRequiredService<AdmissionPipelineReadService>();
			var summary = await WithUnitOfWorkAsync(() => reader.GetStageCountsAsync(filter));
			summary.Sum(stage => stage.Value).ShouldBe((int)(await _applicationAppService.GetPipelineAsync(filter)).TotalCount);
			summary.Single().Id.ShouldEndWith(":FORM");
			var divided = new AdmissionPipelineListInput { AdmissionOfferingId = offering.Id, DivisionId = Guid.NewGuid() };
			(await _applicationAppService.GetPipelineAsync(divided)).TotalCount.ShouldBe(0);
			(await WithUnitOfWorkAsync(() => reader.GetStageCountsAsync(divided))).ShouldBeEmpty();
			(await _applicationAppService.SubmitAsync(application.Id)).ValidationErrors.ShouldBeEmpty();
			(await _applicationAppService.GetPipelineAsync(filter)).TotalCount.ShouldBe(0);
			(await WithUnitOfWorkAsync(() => reader.GetStageCountsAsync(filter))).ShouldBeEmpty();
		});

	[Theory]
	[InlineData(AdmissionTrack.Rte, AdmissionEntryMode.DirectRegistration)]
	[InlineData(AdmissionTrack.Management, AdmissionEntryMode.DirectRegistration)]
	[InlineData(AdmissionTrack.Staff, AdmissionEntryMode.DirectRegistration)]
	[InlineData(AdmissionTrack.Management, AdmissionEntryMode.Both)]
	public Task Special_registration_pipeline_preserves_scope_and_permanent_decision_handover(AdmissionTrack track, AdmissionEntryMode mode) =>
		RunCertificationScenarioAsync(async () =>
		{
			var offering = await CreateSpecialRegistrationOfferingAsync(track, mode);
			var input = SpecialRegistrationInput(offering.Id);
			input.ApplicantDateOfBirth = new DateTime(2015, 12, 5);
			input.GuardianEmail = "ravi.pipeline@example.test";
			var application = await _applicationAppService.StartDirectRegistrationAsync(input);
			var filter = new AdmissionPipelineListInput { MyCases = false, AdmissionOfferingId = offering.Id };
			var row = (await _applicationAppService.GetPipelineAsync(filter)).Items.Single();
			row.Id.ShouldBe(application.Id);
			row.InquiryId.ShouldBeNull();
			row.InquiryNumber.ShouldBeNull();
			row.SourceInquiryAvailable.ShouldBeFalse();
			row.AssignedCounsellorId.ShouldBeNull();
			row.StageType.ShouldBe(AdmissionWorkflowStageType.Form);
			row.ContactPhone.ShouldBe(input.GuardianMobile);
			row.ContactEmail.ShouldBe(input.GuardianEmail);
			row.OpenFollowUpCount.ShouldBe(0);
			row.NextFollowUpAt.ShouldBeNull();
			row.HasOverdueFollowUp.ShouldBeFalse();
			foreach (var search in new[] { input.GuardianMobile, input.GuardianEmail, application.ApplicationNumber })
				(await _applicationAppService.GetPipelineAsync(new() { MyCases = false, AdmissionOfferingId = offering.Id, Search = search })).Items.Single().Id.ShouldBe(application.Id);
			var options = await _applicationAppService.GetPipelineOptionsAsync(filter);
			options.Stages.ShouldContain(item => item.Code == "FORM");
			options.DefaultMyCases.ShouldBeFalse();
			options.Counsellors.ShouldBeEmpty();
			// Legacy ownership filters must not hide unassigned admissions from authorized staff.
			var legacyMyCases = new AdmissionPipelineListInput { MyCases = true, AdmissionOfferingId = offering.Id };
			var legacyCounsellor = new AdmissionPipelineListInput { AssignedCounsellorId = TestUserId, AdmissionOfferingId = offering.Id };
			foreach (var legacyFilter in new[] { legacyMyCases, legacyCounsellor })
			{
				var legacyPage = await _applicationAppService.GetPipelineAsync(legacyFilter);
				legacyPage.TotalCount.ShouldBe(1);
				legacyPage.Items.Single().Id.ShouldBe(application.Id);
			}
			(await _applicationAppService.GetPipelineAsync(new() { MyCases = false, BoardId = Guid.NewGuid() })).TotalCount.ShouldBe(0);
			(await _applicationAppService.GetListAsync(new() { DecisionWorkspaceOnly = true, AdmissionOfferingId = offering.Id })).TotalCount.ShouldBe(0);
			await Should.ThrowAsync<EntityNotFoundException>(() => _applicationAppService.GetFollowUpsAsync(application.Id));
			using (_currentTenant.Change(Guid.NewGuid()))
			{
				(await _applicationAppService.GetPipelineAsync(filter)).TotalCount.ShouldBe(0);
				(await _applicationAppService.GetPipelineAsync(legacyMyCases)).TotalCount.ShouldBe(0);
			}
			using (_principalAccessor.Change(new ClaimsPrincipal(new ClaimsIdentity([
				new Claim(AbpClaimTypes.UserId, Guid.NewGuid().ToString()), new Claim(AbpClaimTypes.UserName, "special-pipeline-no-scope")], "Test"))))
			{
				(await _applicationAppService.GetPipelineAsync(filter)).TotalCount.ShouldBe(0);
				(await _applicationAppService.GetPipelineAsync(legacyMyCases)).TotalCount.ShouldBe(0);
				(await _applicationAppService.GetPipelineOptionsAsync(filter)).Stages.ShouldBeEmpty();
			}

			(await _applicationAppService.SubmitAsync(application.Id)).ValidationErrors.ShouldBeEmpty();
			var decision = await _applicationAppService.GetAsync(application.Id);
			decision.HasReachedDecision.ShouldBe(true);
			(await _applicationAppService.GetPipelineAsync(filter)).TotalCount.ShouldBe(0);
			(await _applicationAppService.GetPipelineOptionsAsync(filter)).Stages.ShouldBeEmpty();
			(await _applicationAppService.GetListAsync(new() { DecisionWorkspaceOnly = true, AdmissionOfferingId = offering.Id })).Items.Single().Id.ShouldBe(application.Id);
			await WithUnitOfWorkAsync(async () =>
			{
				var entity = await _applicationRepository.GetAsync(application.Id);
				entity.ReopenForManagedReview();
				entity.SetCurrentStage(row.CurrentStageInstanceId!.Value);
				await _applicationRepository.UpdateAsync(entity, true);
			});
			(await _applicationAppService.GetPipelineAsync(filter)).TotalCount.ShouldBe(0);
			var corrected = (await _applicationAppService.GetListAsync(new() { DecisionWorkspaceOnly = true, AdmissionOfferingId = offering.Id })).Items.Single();
			corrected.Id.ShouldBe(application.Id);
			corrected.DecisionEnteredAt.ShouldBe(decision.DecisionEnteredAt);
		});
}
