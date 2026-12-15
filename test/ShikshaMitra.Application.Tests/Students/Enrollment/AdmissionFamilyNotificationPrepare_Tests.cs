using System;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public async Task AdmissionFamilyPrepare_reuses_source_owned_drafts_without_attempting_delivery()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var fixture = await ParentFixtureAsync(withDocuments: true);
		var applicationId = fixture.Application.Id;
		var family = GetRequiredService<IAdmissionFamilyNotificationAppService>();
		var registration = await family.GetAsync(applicationId);
		registration.CanPrepareDecision.ShouldBeFalse();
		registration.CanPrepareDocumentReminder.ShouldBeTrue();
		registration.DocumentReminderRecipient.ShouldBe("Mother Test");

		var reminderInput = new PrepareAdmissionFamilyNotificationDto
		{
			ConcurrencyStamp = registration.ConcurrencyStamp, IdempotencyKey = "prepare-document-reminder"
		};
		var reminder = await family.PrepareDocumentReminderAsync(applicationId, reminderInput);
		(await family.PrepareDocumentReminderAsync(applicationId, reminderInput)).CampaignId.ShouldBe(reminder.CampaignId);
		reminder.Body.ShouldNotContain(fixture.Token);

		await WithUnitOfWorkAsync(async () =>
		{
			var applicant = await _applicantRepository.GetAsync(fixture.Application.ApplicantId);
			applicant.SetProperty("AdmissionStudentField.Father.Name", "Father Test");
			applicant.SetProperty("AdmissionStudentField.Father.Email", "father@example.test");
			applicant.SetProperty(StudentFamilyContactSelection.SelectionKey, "father");
			await _applicantRepository.UpdateAsync(applicant, true);
			var application = await _applicationRepository.GetAsync(applicationId);
			application.Submit();
			application.Waitlist(TestUserId, "Internal decision rationale.");
			await _applicationRepository.UpdateAsync(application, true);
		});

		var stale = await Should.ThrowAsync<BusinessException>(() => family.PrepareDecisionAsync(applicationId, new()
		{
			ConcurrencyStamp = registration.ConcurrencyStamp, IdempotencyKey = "prepare-stale-decision"
		}));
		stale.Code.ShouldBe(AdmissionParentRegistrationErrors.Conflict);
		var waitlisted = await family.GetAsync(applicationId);
		waitlisted.CanPrepareDecision.ShouldBeTrue();
		waitlisted.DecisionRecipient.ShouldBe("Father Test");
		waitlisted.DecisionCampaign.ShouldBeNull();
		var decisionInput = new PrepareAdmissionFamilyNotificationDto
		{
			ConcurrencyStamp = waitlisted.ConcurrencyStamp, IdempotencyKey = "prepare-waitlist-decision"
		};
		var decision = await family.PrepareDecisionAsync(applicationId, decisionInput);
		(await family.PrepareDecisionAsync(applicationId, decisionInput)).CampaignId.ShouldBe(decision.CampaignId);
		decision.CampaignId.ShouldNotBe(reminder.CampaignId);
		decision.Body.ShouldContain("waitlisted");
		decision.Body.ShouldNotContain("Internal decision rationale.");

		var communication = GetRequiredService<ICommunicationAppService>();
		var attempts = GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
		foreach (var (draft, source, address) in new[]
		{
			(reminder, AdmissionFamilyNotificationAppService.ReminderSource, "mother@example.test"),
			(decision, AdmissionFamilyNotificationAppService.DecisionSource, "father@example.test")
		})
		{
			var edit = await Should.ThrowAsync<BusinessException>(() => communication.UpdateCampaignAsync(draft.CampaignId, new()
			{
				Title = "Generic replacement", Body = "Generic replacement"
			}));
			edit.Code.ShouldBe("Communication:IntegrationCampaignReadOnly");
			var stored = await communication.GetCampaignAsync(draft.CampaignId);
			stored.SourceEntityType.ShouldBe(source);
			stored.SourceEntityId.ShouldBe(applicationId);
			stored.Status.ShouldBe(CommunicationCampaignStatus.Draft);
			stored.Body.ShouldBe(draft.Body);
			stored.LinkUrl.ShouldBeNull();
			stored.PublishedAt.ShouldBeNull();
			stored.Channels.ShouldHaveSingleItem().ShouldBe(CommunicationChannelType.Email);
			var recipient = stored.AudienceDefinition.ExplicitRecipients.ShouldHaveSingleItem();
			recipient.RecipientId.ShouldBe(fixture.Application.ApplicantId);
			recipient.Email.ShouldBe(address);
			(await WithUnitOfWorkAsync(() => attempts.CountAsync(row => row.CampaignId == draft.CampaignId))).ShouldBe(0);
		}
	}
}
