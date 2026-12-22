using System;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using Shouldly;
using Volo.Abp;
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
		registration.CanPrepareDocumentReminder.ShouldBeTrue();
		registration.DocumentReminderRecipient.ShouldBe("Mother Test");

		var reminderInput = new PrepareAdmissionFamilyNotificationDto
		{
			ConcurrencyStamp = registration.ConcurrencyStamp, IdempotencyKey = "prepare-document-reminder"
		};
		var reminder = await family.PrepareDocumentReminderAsync(applicationId, reminderInput);
		(await family.PrepareDocumentReminderAsync(applicationId, reminderInput)).CampaignId.ShouldBe(reminder.CampaignId);
		reminder.Body.ShouldNotContain(fixture.Token);

		var communication = GetRequiredService<ICommunicationAppService>();
		var attempts = GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
		var edit = await Should.ThrowAsync<BusinessException>(() => communication.UpdateCampaignAsync(reminder.CampaignId, new()
		{
			Title = "Generic replacement", Body = "Generic replacement"
		}));
		edit.Code.ShouldBe("Communication:IntegrationCampaignReadOnly");
		var stored = await communication.GetCampaignAsync(reminder.CampaignId);
		stored.SourceEntityType.ShouldBe(AdmissionFamilyNotificationAppService.ReminderSource);
		stored.SourceEntityId.ShouldBe(applicationId);
		stored.Status.ShouldBe(CommunicationCampaignStatus.Draft);
		stored.Body.ShouldBe(reminder.Body);
		stored.LinkUrl.ShouldBeNull();
		stored.PublishedAt.ShouldBeNull();
		stored.Channels.ShouldHaveSingleItem().ShouldBe(CommunicationChannelType.Email);
		var recipient = stored.AudienceDefinition.ExplicitRecipients.ShouldHaveSingleItem();
		recipient.RecipientId.ShouldBe(fixture.Application.ApplicantId);
		recipient.Email.ShouldBe("mother@example.test");
		(await WithUnitOfWorkAsync(() => attempts.CountAsync(row => row.CampaignId == reminder.CampaignId))).ShouldBe(0);

		// Previously prepared decision emails remain visible in history but cannot be sent or modified.
		var legacyId = Guid.NewGuid();
		await WithUnitOfWorkAsync(async () =>
		{
			var campaigns = GetRequiredService<IRepository<CommunicationCampaign, Guid>>();
			var source = await campaigns.GetAsync(reminder.CampaignId);
			await campaigns.InsertAsync(new CommunicationCampaign(legacyId, TestTenantId)
			{
				AcademicYearId = source.AcademicYearId, AcademicMediumId = source.AcademicMediumId,
				SourceModule = CommunicationSourceModule.Student, SourceEntityType = AdmissionFamilyNotificationAppService.DecisionSource,
				SourceEntityId = applicationId, CampaignType = "Notification", Title = "Retired admission email", Body = "Existing decision",
				Status = CommunicationCampaignStatus.Draft, ChannelsJson = source.ChannelsJson, AudienceDefinitionJson = source.AudienceDefinitionJson
			}, true);
		});
		(await communication.GetCampaignAsync(legacyId)).Body.ShouldBe("Existing decision");
		(await Should.ThrowAsync<BusinessException>(() => communication.SubmitForApprovalAsync(legacyId))).Code.ShouldBe("Communication:IntegrationCampaignReadOnly");
		(await Should.ThrowAsync<BusinessException>(() => communication.PublishCampaignAsync(legacyId))).Code.ShouldBe("Communication:IntegrationCampaignReadOnly");
		(await communication.GetCampaignAsync(legacyId)).Status.ShouldBe(CommunicationCampaignStatus.Draft);
		(await WithUnitOfWorkAsync(() => attempts.CountAsync(row => row.CampaignId == legacyId))).ShouldBe(0);
	}
}
