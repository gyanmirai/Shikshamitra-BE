using System;
using System.Collections.Generic;
using System.Net.Mail;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Emailing;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public async Task AdmissionFamilyPublish_can_request_approval_when_rules_change_after_drafting()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var fixture = await ParentFixtureAsync(withDocuments: true);
		var notifications = GetRequiredService<IAdmissionFamilyNotificationAppService>();
		var state = await notifications.GetAsync(fixture.Application.Id);
		var draft = await notifications.PrepareDocumentReminderAsync(fixture.Application.Id,
			new() { ConcurrencyStamp = state.ConcurrencyStamp, IdempotencyKey = "before-new-approval-rule" });
		draft.Status.ShouldBe("Draft");
		draft.RequiresApproval.ShouldBeFalse();
		await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<CommunicationApprovalRule, Guid>>().InsertAsync(
			new(Guid.NewGuid(), TestTenantId) { RuleName = "New email approval rule", Channel = CommunicationChannelType.Email, IsEnabled = true, RequiresApproval = true }, true));

		var current = (await notifications.GetAsync(fixture.Application.Id)).DocumentReminderCampaign!;
		current.CampaignId.ShouldBe(draft.CampaignId);
		current.RequiresApproval.ShouldBeTrue();
		var communication = GetRequiredService<ICommunicationAppService>();
		var submitted = await communication.SubmitForApprovalAsync(draft.CampaignId);
		submitted.Status.ShouldBe(CommunicationCampaignStatus.PendingApproval);
		submitted.ApprovalRequired.ShouldBeTrue();
		var approved = await communication.ApproveCampaignAsync(draft.CampaignId, new());
		approved.Status.ShouldBe(CommunicationCampaignStatus.Approved);
		var invalid = await Should.ThrowAsync<BusinessException>(() => communication.SubmitForApprovalAsync(draft.CampaignId));
		invalid.Code.ShouldBe("AdmissionFamilyNotification:Unavailable");
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task AdmissionFamilyPublish_only_prepares_a_retry_after_a_confirmed_rejection(bool confirmed)
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var fixture = await ParentFixtureAsync(withDocuments: true);
		await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<ChannelProviderSetting, Guid>>().InsertAsync(new(Guid.NewGuid(), TestTenantId)
		{
			Channel = CommunicationChannelType.Email, ProviderName = "SMTP", IsDefault = true, IsEnabled = true,
			Status = CommunicationProviderStatus.Enabled, ConsentRequired = false, TemplateApprovalRequired = false
		}, true));
		var config = GetRequiredService<IConfiguration>();
		var previousClientUrl = config["App:ClientUrl"];
		config["App:ClientUrl"] = "https://school.example.test";
		try
		{
			var sender = Substitute.For<IEmailSender>();
			sender.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())
				.Returns(_ => Task.FromException(confirmed ? new SmtpException(SmtpStatusCode.MailboxUnavailable) : new TimeoutException()));
			var communication = ActivatorUtilities.CreateInstance<CommunicationAppService>(ServiceProvider,
				(IEnumerable<ICommunicationChannelGateway>)[new SmtpCommunicationChannelGateway(sender)]);
			communication.LazyServiceProvider = GetRequiredService<CommunicationAppService>().LazyServiceProvider;
			var notifications = GetRequiredService<IAdmissionFamilyNotificationAppService>();
			var state = await notifications.GetAsync(fixture.Application.Id);
			var original = await notifications.PrepareDocumentReminderAsync(fixture.Application.Id,
				new() { ConcurrencyStamp = state.ConcurrencyStamp, IdempotencyKey = "initial-delivery" });
			var sent = await WithUnitOfWorkAsync(() => communication.PublishCampaignAsync(original.CampaignId));
			sent.Status.ShouldBe(CommunicationCampaignStatus.Failed);
			var current = (await notifications.GetAsync(fixture.Application.Id)).DocumentReminderCampaign!;
			current.CanRetry.ShouldBe(confirmed);
			var regularPrepare = await notifications.PrepareDocumentReminderAsync(fixture.Application.Id,
				new() { ConcurrencyStamp = state.ConcurrencyStamp, IdempotencyKey = "ordinary-prepare" });
			regularPrepare.CampaignId.ShouldBe(original.CampaignId);

			var retry = new PrepareAdmissionFamilyNotificationDto
			{
				ConcurrencyStamp = state.ConcurrencyStamp, IdempotencyKey = "explicit-retry", RetryCampaignId = original.CampaignId
			};
			if (confirmed)
			{
				var replacement = await notifications.PrepareDocumentReminderAsync(fixture.Application.Id, retry);
				replacement.CampaignId.ShouldNotBe(original.CampaignId);
				replacement.Status.ShouldBe("Draft");
				(await notifications.PrepareDocumentReminderAsync(fixture.Application.Id, retry)).ShouldBe(replacement);
				await Should.ThrowAsync<BusinessException>(() => notifications.PrepareDocumentReminderAsync(fixture.Application.Id,
					new() { ConcurrencyStamp = state.ConcurrencyStamp, IdempotencyKey = "duplicate-retry", RetryCampaignId = original.CampaignId }));
			}
			else
			{
				await Should.ThrowAsync<BusinessException>(() => notifications.PrepareDocumentReminderAsync(fixture.Application.Id, retry));
			}

			var attempts = GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
			var originalAttempt = (await WithUnitOfWorkAsync(() => attempts.GetListAsync(row => row.CampaignId == original.CampaignId))).ShouldHaveSingleItem();
			originalAttempt.ErrorCode.ShouldBe(confirmed ? "SMTP_SEND_FAILED" : "SMTP_SEND_UNCONFIRMED");
			await sender.Received(1).SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
		}
		finally
		{
			config["App:ClientUrl"] = previousClientUrl;
		}
	}

	[Fact]
	public async Task AdmissionFamilyPublish_sends_the_document_reminder_once_approved_without_storing_the_link()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var fixture = await ParentFixtureAsync(withDocuments: true);
		await WithUnitOfWorkAsync(async () =>
		{
			await GetRequiredService<IRepository<CommunicationApprovalRule, Guid>>().InsertAsync(new(Guid.NewGuid(), TestTenantId)
			{
				RuleName = "Approve admissions email", Channel = CommunicationChannelType.Email, RequiresApproval = true, IsEnabled = true
			}, true);
			await GetRequiredService<IRepository<ChannelProviderSetting, Guid>>().InsertAsync(new(Guid.NewGuid(), TestTenantId)
			{
				Channel = CommunicationChannelType.Email, ProviderName = "SMTP", IsDefault = true, IsEnabled = true,
				Status = CommunicationProviderStatus.Enabled, ConsentRequired = false, TemplateApprovalRequired = false
			}, true);
		});
		var config = GetRequiredService<IConfiguration>();
		var previousClientUrl = config["App:ClientUrl"];
		config["App:ClientUrl"] = "https://school.example.test";
		try
		{
			var sender = Substitute.For<IEmailSender>();
			var communication = ActivatorUtilities.CreateInstance<CommunicationAppService>(ServiceProvider,
				(IEnumerable<ICommunicationChannelGateway>)[new SmtpCommunicationChannelGateway(sender)]);
			communication.LazyServiceProvider = GetRequiredService<CommunicationAppService>().LazyServiceProvider;
			var notifications = GetRequiredService<IAdmissionFamilyNotificationAppService>();
			var state = await notifications.GetAsync(fixture.Application.Id);
			var draft = await notifications.PrepareDocumentReminderAsync(fixture.Application.Id, new()
			{
				ConcurrencyStamp = state.ConcurrencyStamp, IdempotencyKey = "publish-document-reminder"
			});
			draft.Status.ShouldBe(nameof(CommunicationCampaignStatus.PendingApproval));
			var attempts = GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
			var blocked = await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => communication.PublishCampaignAsync(draft.CampaignId)));
			blocked.Code.ShouldBe("Communication:ApprovalRequired");
			(await WithUnitOfWorkAsync(() => attempts.CountAsync(row => row.CampaignId == draft.CampaignId))).ShouldBe(0);
			await sender.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());

			var storedCommunication = GetRequiredService<ICommunicationAppService>();
			var approved = await storedCommunication.ApproveCampaignAsync(draft.CampaignId, new());
			approved.Status.ShouldBe(CommunicationCampaignStatus.Approved);
			var sent = await WithUnitOfWorkAsync(() => communication.PublishCampaignAsync(draft.CampaignId));
			sent.Status.ShouldBe(CommunicationCampaignStatus.Sent);
			var url = $"https://school.example.test/admission-registration#token={fixture.Token}";
			await sender.Received(1).SendAsync("mother@example.test", draft.Subject!, Arg.Is<string>(body => body.Contains(url)), false);
			var saved = await storedCommunication.GetCampaignAsync(draft.CampaignId);
			saved.PublishedAt.ShouldNotBeNull();
			saved.Body.ShouldBe(draft.Body);
			saved.Body.ShouldNotContain(fixture.Token);
			saved.LinkUrl.ShouldBeNull();
			var attempt = (await WithUnitOfWorkAsync(() => attempts.GetListAsync(row => row.CampaignId == draft.CampaignId))).ShouldHaveSingleItem();
			attempt.Status.ShouldBe(CommunicationDeliveryStatus.Sent);
			attempt.Destination.ShouldBe("mother@example.test");
			attempt.ErrorMessage.ShouldBeNull();
		}
		finally
		{
			config["App:ClientUrl"] = previousClientUrl;
		}
	}
}
