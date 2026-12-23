using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Reconsider_rejected_admission_preserves_history_and_finalizes_once(bool completedDecision) =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateCertificationFixtureAsync("Reconsider", completeWorkflow: false);
			var application = await _applicationAppService.GetAsync(fixture.Application.Id);
			var stageId = application.CurrentStageInstanceId!.Value;
			var rejected = await _applicationAppService.RejectAsync(application.Id, Decision(application, "Original rejection"));
			rejected.Status.ShouldBe(AdmissionApplicationStatus.Rejected);
			if (completedDecision)
			{
				await CompleteCertificationWorkflowAsync(application.Id);
				rejected = await _applicationAppService.GetAsync(application.Id);
				(await _applicationAppService.GetWorkflowAsync(application.Id)).Status.ShouldBe(AdmissionWorkflowInstanceStatus.Completed);
			}
			await Should.ThrowAsync<BusinessException>(() => _applicationAppService.ReconsiderAsync(application.Id,
				new() { Reason = " ", ConcurrencyStamp = rejected.ConcurrencyStamp }));
			await Should.ThrowAsync<BusinessException>(() => _applicationAppService.ReconsiderAsync(application.Id,
				new() { Reason = "Correct decision", ConcurrencyStamp = "stale" }));
			var reopened = await _applicationAppService.ReconsiderAsync(application.Id, Decision(rejected, "Correct decision"));
			reopened.Id.ShouldBe(application.Id);
			reopened.Status.ShouldBe(AdmissionApplicationStatus.Submitted);
			reopened.CurrentStageInstanceId.ShouldBe(stageId);
			(await _applicationAppService.GetWorkflowAsync(application.Id)).Status.ShouldBe(AdmissionWorkflowInstanceStatus.Active);
			var history = await _applicationAppService.GetDecisionHistoryAsync(application.Id);
			history.ShouldContain(item => item.Status == AdmissionApplicationStatus.Rejected && item.Reason == "Original rejection");
			history.ShouldContain(item => item.Status == AdmissionApplicationStatus.Submitted && item.Reason == "Correct decision");
			await Should.ThrowAsync<BusinessException>(() => _applicationAppService.ReconsiderAsync(application.Id, Decision(reopened, "Repeated")));
			var command = CombinedFinalization(reopened, "reconsider-finalize");
			var finalized = await _applicationAppService.ApproveAndFinalizeAsync(application.Id, command);
			finalized.Application.Status.ShouldBe(AdmissionApplicationStatus.AdmissionFinalized);
			finalized.StudentId.ShouldBe(fixture.Applicant.ReservedStudentId);
			(await _applicationAppService.ApproveAndFinalizeAsync(application.Id, command)).StudentId.ShouldBe(finalized.StudentId);
			await WithUnitOfWorkAsync(async () =>
				(await _onboardingCaseRepository.CountAsync(item => item.ApplicationId == application.Id)).ShouldBe(1));
		});
}
