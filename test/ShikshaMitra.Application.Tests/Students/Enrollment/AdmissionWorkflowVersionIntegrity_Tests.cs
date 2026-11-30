using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Workflow_draft_must_change_from_the_current_published_version_before_publish() =>
		RunCertificationScenarioAsync(async () =>
		{
			var original = await CreateDirectPublicationDraftAsync();
			var first = await _workflowAppService.PublishAsync(original.Id, original.ConcurrencyStamp);
			var draft = await _workflowAppService.CreateNewVersionAsync(first.Id);
			draft.Stages.Single().Id.ShouldNotBe(first.Stages.Single().Id);

			var unchanged = ToUpdateInput(draft);
			draft = await _workflowAppService.UpdateAsync(draft.Id, unchanged);
			var validation = await _workflowAppService.ValidateAsync(draft.Id);
			validation.IsValid.ShouldBeFalse();
			validation.Issues.ShouldContain(issue => issue.Code == "Admissions.WorkflowVersionUnchanged" &&
				issue.Message.Contains("published v1"));

			var rejected = await Should.ThrowAsync<BusinessException>(() =>
				_workflowAppService.PublishAsync(draft.Id, draft.ConcurrencyStamp));
			rejected.Code.ShouldBe("Admissions.WorkflowVersionUnchanged");
			(await Should.ThrowAsync<BusinessException>(() => _workflowAppService.PublishWithGovernanceAsync(
				draft.Id, new() { ConcurrencyStamp = draft.ConcurrencyStamp }))).Code.ShouldBe(rejected.Code);
			var retained = await _workflowAppService.GetAsync(draft.Id);
			retained.Status.ShouldBe(AdmissionWorkflowStatus.Draft);
			retained.ConcurrencyStamp.ShouldBe(draft.ConcurrencyStamp);
			(await _workflowAppService.GetAsync(first.Id)).Status.ShouldBe(AdmissionWorkflowStatus.Published);

			var edit = ToUpdateInput(retained);
			edit.Stages.Single().Name = "Updated admission decision";
			draft = await _workflowAppService.UpdateAsync(draft.Id, edit);
			(await _workflowAppService.ValidateAsync(draft.Id)).IsValid.ShouldBeTrue();
			draft = await _workflowAppService.GetAsync(draft.Id);
			var second = await _workflowAppService.PublishAsync(draft.Id, draft.ConcurrencyStamp);
			second.Version.ShouldBe(2);

			var rollback = await _workflowAppService.CreateRollbackDraftAsync(first.Id,
				new() { ChangeReason = "Restore the original decision wording" });
			var third = await _workflowAppService.PublishAsync(rollback.Id, rollback.ConcurrencyStamp);
			third.Version.ShouldBe(3);
			third.Stages.Single().Name.ShouldBe(first.Stages.Single().Name);
			(await _workflowAppService.GetAsync(second.Id)).Status.ShouldBe(AdmissionWorkflowStatus.Superseded);

			var repeat = await _workflowAppService.CreateNewVersionAsync(first.Id);
			(await _workflowAppService.ValidateAsync(repeat.Id)).Issues.ShouldContain(issue =>
				issue.Code == "Admissions.WorkflowVersionUnchanged" && issue.Message.Contains("published v3"));
		});
}
