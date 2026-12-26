using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Emailing;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData("Sent")]
	[InlineData("Rejected")]
	[InlineData("Unknown")]
	public Task Public_inquiry_acknowledgement_sends_one_campaign_with_reference_and_retries_definite_rejection(string outcome) =>
		RunCertificationScenarioAsync(async () =>
		{
			var offering = await CreateConfiguredInquiryOfferingAsync();
			var service = GetRequiredService<IAdmissionPublicInquiryAppService>();
			var link = await CreatePublicSiblingLinkAsync(service, offering);
			var input = PublicSiblingInput(offering, "Receipt child");
			input.RequestId = Guid.NewGuid();
			using (_currentTenant.Change(null))
			using (_principalAccessor.Change(new ClaimsPrincipal(new ClaimsIdentity())))
			{
				await service.SubmitPublicAsync(link.Token, input);
				await service.SubmitPublicAsync(link.Token, input);
			}

			var inquiries = GetRequiredService<IRepository<AdmissionInquiry, Guid>>();
			var inquiry = (await inquiries.GetListAsync(row => row.AdmissionOfferingId == offering.Id)).ShouldHaveSingleItem();
			inquiry.GetProperty<DateTime?>("AcknowledgementEmailRequestedAt").ShouldNotBeNull();
			inquiry.NextEmailDueAt.ShouldBe(inquiry.GetProperty<DateTime?>("AcknowledgementEmailRequestedAt"));
			await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<ChannelProviderSetting, Guid>>().InsertAsync(new(Guid.NewGuid(), TestTenantId)
			{
				Channel = CommunicationChannelType.Email, ProviderName = "SMTP", IsDefault = true, IsEnabled = true,
				Status = CommunicationProviderStatus.Enabled, ConsentRequired = true, TemplateApprovalRequired = false
			}, true));
			var sender = Substitute.For<IEmailSender>();
			var sends = 0;
			sender.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())
				.Returns(_ => outcome switch
				{
					"Rejected" when ++sends == 1 => Task.FromException(new SmtpException(SmtpStatusCode.MailboxUnavailable)),
					"Unknown" => Task.FromException(new TimeoutException()),
					_ => Task.CompletedTask
				});
			var communication = ActivatorUtilities.CreateInstance<CommunicationAppService>(ServiceProvider,
				(IEnumerable<ICommunicationChannelGateway>)[new SmtpCommunicationChannelGateway(sender)]);
			communication.LazyServiceProvider = GetRequiredService<CommunicationAppService>().LazyServiceProvider;
			var dispatcher = ActivatorUtilities.CreateInstance<AdmissionInquiryAcknowledgementEmailDispatcher>(ServiceProvider, communication);
			await dispatcher.DispatchAsync(inquiry.Id);

			if (outcome == "Rejected")
			{
				await WithUnitOfWorkAsync(async () =>
				{
					var current = await inquiries.GetAsync(inquiry.Id);
					current.GetProperty<string>("AcknowledgementEmailStatus").ShouldBe("Pending");
					current.NextEmailDueAt.ShouldNotBeNull().ShouldBeGreaterThan(DateTime.UtcNow);
					current.SetAcknowledgementEmailState("Pending", DateTime.UtcNow.AddMinutes(-1));
					await inquiries.UpdateAsync(current, true);
				});
				await dispatcher.DispatchAsync(inquiry.Id);
			}
			await dispatcher.DispatchAsync(inquiry.Id);

			var campaigns = GetRequiredService<IRepository<CommunicationCampaign, Guid>>();
			var campaign = (await campaigns.GetListAsync(row => row.SourceEntityId == inquiry.Id &&
				row.SourceEntityType == "AdmissionInquiryAcknowledgement")).ShouldHaveSingleItem();
			campaign.Subject.ShouldNotBeNull().ShouldContain(inquiry.InquiryNumber);
			campaign.Body.ShouldContain(inquiry.InquiryNumber);
			campaign.Body.ShouldContain("Receipt child");
			campaign.Status.ShouldBe(outcome == "Unknown" ? CommunicationCampaignStatus.Failed : CommunicationCampaignStatus.Sent);
			(await inquiries.GetAsync(inquiry.Id)).Status.ShouldBe(AdmissionInquiryStatus.New);
			(await inquiries.GetAsync(inquiry.Id)).GetProperty<string>("AcknowledgementEmailStatus").ShouldBe(outcome == "Unknown" ? "Failed" : "Sent");
			(await inquiries.GetAsync(inquiry.Id)).NextEmailDueAt.ShouldBeNull();
			await sender.Received(outcome == "Rejected" ? 2 : 1).SendAsync("amit@example.com",
				Arg.Is<string>(value => value.Contains(inquiry.InquiryNumber)),
				Arg.Is<string>(value => value.Contains(inquiry.InquiryNumber) && value.Contains("Receipt child")), false);
			var attempts = await GetRequiredService<IRepository<DeliveryAttempt, Guid>>().GetListAsync(row => row.CampaignId == campaign.Id);
			attempts.Count.ShouldBe(outcome == "Rejected" ? 2 : 1);
			attempts.OrderBy(row => row.AttemptNumber).Last().Status.ShouldBe(outcome == "Unknown" ? CommunicationDeliveryStatus.Failed : CommunicationDeliveryStatus.Sent);
		});
}
