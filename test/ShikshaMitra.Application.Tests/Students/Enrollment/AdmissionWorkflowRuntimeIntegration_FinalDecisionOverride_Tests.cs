using System;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Final_decision_cannot_be_bypassed_and_remains_available_for_an_authorized_decision() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateCertificationFixtureAsync("FinalDecisionOverride", completeWorkflow: false);
			var application = fixture.Application;
			var id = application.Id;
			var stageId = application.CurrentStageInstanceId!.Value;
			var initialWorkflow = await _applicationAppService.GetWorkflowAsync(id);
			var stage = initialWorkflow.Stages.Single(item => item.Id == stageId);
			stage.StageType.ShouldBe(AdmissionWorkflowStageType.Approval);
			stage.IsTerminalStage.ShouldBeTrue();
			application.Status.ShouldBe(AdmissionApplicationStatus.Submitted);
			initialWorkflow.PrincipalFinalizationRequired.ShouldBeFalse();

			async Task AssertBlockedAsync(AdmissionApplicationDto current, bool skip, bool adminOverride, string key)
			{
				var before = await _applicationAppService.GetWorkflowAsync(id);
				var decisions = await _applicationAppService.GetDecisionHistoryAsync(id);
				var error = await Should.ThrowAsync<BusinessException>(() => _applicationAppService.AdvanceWorkflowAsync(id, new()
				{
					ExpectedCurrentStageInstanceId = stageId, ConcurrencyStamp = current.ConcurrencyStamp,
					IdempotencyKey = key, SkipCurrentStage = skip, AdminOverride = adminOverride,
					Reason = "Emergency routing requested before a final decision"
				}));
				error.Code.ShouldBe(AdmissionApplicationErrorCodes.StageCannotAdvance);
				var unchanged = await _applicationAppService.GetAsync(id);
				unchanged.Status.ShouldBe(current.Status);
				unchanged.ConcurrencyStamp.ShouldBe(current.ConcurrencyStamp);
				var after = await _applicationAppService.GetWorkflowAsync(id);
				after.Status.ShouldBe(AdmissionWorkflowInstanceStatus.Active);
				after.CurrentStageInstanceId.ShouldBe(stageId);
				after.Stages.Single(item => item.Id == stageId).Status.ShouldBe(AdmissionRuntimeStageStatus.Active);
				after.History.Select(item => item.Id).ShouldBe(before.History.Select(item => item.Id));
				(await _applicationAppService.GetDecisionHistoryAsync(id)).Select(item => item.Id).ShouldBe(decisions.Select(item => item.Id));
			}

			await AssertBlockedAsync(application, skip: false, adminOverride: true, "override-final");
			await AssertBlockedAsync(application, skip: true, adminOverride: true, "override-skip-final");

			// A historical published stage may allow an ordinary skip; the final decision is still mandatory.
			await WithUnitOfWorkAsync(async () =>
			{
				var instance = await GetRequiredService<IRepository<AdmissionApplicationStageInstance, Guid>>().GetAsync(stageId);
				var definitions = GetRequiredService<IRepository<AdmissionWorkflowStageDefinition, Guid>>();
				var definition = await definitions.GetAsync(instance.DefinitionStageId);
				definition.Update(definition.Code, definition.Name, definition.StageType, definition.DisplayOrder,
					false, true, definition.Description, definition.ConfigurationJson, definition.IsEntryStage, definition.IsTerminalStage);
				await definitions.UpdateAsync(definition, true);
			});
			(await _applicationAppService.GetWorkflowAsync(id)).Stages.Single(item => item.Id == stageId).AllowManualSkip.ShouldBeFalse();
			await AssertBlockedAsync(application, skip: true, adminOverride: false, "ordinary-skip-final");
			var waitlisted = await _applicationAppService.WaitlistAsync(id, Decision(application, "Awaiting a seat decision"));
			waitlisted.Status.ShouldBe(AdmissionApplicationStatus.Waitlisted);
			await AssertBlockedAsync(waitlisted, skip: false, adminOverride: true, "override-waitlisted");

			var approved = await _applicationAppService.ApproveAsync(id, Decision(waitlisted, "Admission approved"));
			approved.Status.ShouldBe(AdmissionApplicationStatus.Approved);
			await CompleteCertificationWorkflowAsync(id);
			var completed = await _applicationAppService.GetWorkflowAsync(id);
			completed.Status.ShouldBe(AdmissionWorkflowInstanceStatus.Completed);
			completed.Stages.Single(item => item.Id == stageId).Status.ShouldBe(AdmissionRuntimeStageStatus.Completed);
			var finalization = await _applicationAppService.ApproveAndFinalizeAsync(id,
				CombinedFinalization(await _applicationAppService.GetAsync(id), "finalize-after-blocked-overrides"));
			finalization.Application.Status.ShouldBe(AdmissionApplicationStatus.AdmissionFinalized);
			finalization.StudentId.ShouldBe(fixture.Applicant.ReservedStudentId);
		});
}
