using System;
using System.Net.Mail;
using System.Threading.Tasks;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionInquiryAcknowledgementEmailDispatcher(
	IRepository<AdmissionInquiry, Guid> inquiries, IRepository<AdmissionCycle, Guid> cycles,
	CommunicationAppService communications, IUnitOfWorkManager units, ICurrentTenant tenant) : ITransientDependency
{
	private const string RequestedAt = "AcknowledgementEmailRequestedAt";
	private const string Status = "AcknowledgementEmailStatus";
	private const string Recipient = "AcknowledgementEmailRecipient";
	private const string NextAttemptAt = "AcknowledgementEmailNextAttemptAt";

	// Persist the intent with the inquiry and its consent. The worker processes only committed
	// submissions, so email availability never prevents the parent from submitting an inquiry.
	public static void Request(AdmissionInquiry inquiry)
	{
		if (inquiry.GetProperty<DateTime?>(RequestedAt).HasValue) return;
		var email = inquiry.Email;
		inquiry.SetProperty(RequestedAt, DateTime.UtcNow);
		inquiry.SetProperty(Recipient, email);
		SetState(inquiry, MailAddress.TryCreate(email, out var address) &&
			string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase) ? "Pending" : "Skipped");
	}

	public static bool IsDue(AdmissionInquiry inquiry, DateTime now) =>
		inquiry.GetProperty<DateTime?>(RequestedAt).HasValue &&
		(inquiry.GetProperty<string>(Status) is "Pending" or "PendingApproval" or "Processing") &&
		(!inquiry.GetProperty<DateTime?>(NextAttemptAt).HasValue ||
			inquiry.GetProperty<DateTime?>(NextAttemptAt) <= now);

	public async Task DispatchAsync(Guid id)
	{
		Guid campaignId;
		using (var prepare = units.Begin(requiresNew: true, isTransactional: true))
		{
			var inquiry = await inquiries.GetAsync(id);
			if (inquiry.TenantId != tenant.Id || !IsDue(inquiry, DateTime.UtcNow)) return;
			if (inquiry.GetProperty<string>(Status) == "Processing")
			{
				// If a process stopped while sending, acceptance may be unknown.
				SetState(inquiry, "NeedsReview");
				await inquiries.UpdateAsync(inquiry, false);
				await prepare.CompleteAsync();
				return;
			}
			if (!RecipientUnchanged(inquiry))
			{
				SetState(inquiry, "Skipped");
				await inquiries.UpdateAsync(inquiry, false);
				await prepare.CompleteAsync();
				return;
			}
			var campaign = await communications.PrepareInquiryAcknowledgementAsync(inquiry,
				await cycles.GetAsync(inquiry.AdmissionCycleId), inquiry.GetProperty<string>(Recipient)!);
			campaignId = campaign.Id;
			inquiry.SetProperty("AcknowledgementEmailCampaignId", campaignId);
			SetState(inquiry, "Processing", DateTime.UtcNow.AddMinutes(10));
			// Commit the optimistic claim and single campaign before delivery.
			await inquiries.UpdateAsync(inquiry, false);
			await prepare.CompleteAsync();
		}

		using var delivery = units.Begin(requiresNew: true, isTransactional: true);
		var current = await inquiries.GetAsync(id);
		try
		{
			if (!RecipientUnchanged(current))
			{
				SetState(current, "Skipped");
			}
			else
			{
				var (campaign, retryable) = await communications.PublishInquiryAcknowledgementAsync(campaignId, current);
				var status = retryable ? "Pending" : !string.IsNullOrWhiteSpace(campaign.RejectionReason) ? "Skipped" : campaign.Status switch
				{
					CommunicationCampaignStatus.PendingApproval => "PendingApproval",
					CommunicationCampaignStatus.Sent => "Sent",
					CommunicationCampaignStatus.Cancelled => "Skipped",
					CommunicationCampaignStatus.Failed or CommunicationCampaignStatus.PartiallyFailed => "Failed",
					_ => "Queued"
				};
				SetState(current, status, status is "Pending" or "PendingApproval" ? DateTime.UtcNow.AddMinutes(5) : null);
			}
		}
		catch (BusinessException error) when (error.Code is "Communication:ProviderMissing" or "Communication:GatewayMissing" or "Communication:ApprovalRequired")
		{
			SetState(current, error.Code == "Communication:ApprovalRequired" ? "PendingApproval" : "Pending", DateTime.UtcNow.AddMinutes(5));
		}
		catch (Exception)
		{
			SetState(current, "NeedsReview");
		}
		await inquiries.UpdateAsync(current, false);
		await delivery.CompleteAsync();
	}

	private static bool RecipientUnchanged(AdmissionInquiry inquiry) =>
		!string.IsNullOrWhiteSpace(inquiry.Email) &&
		string.Equals(inquiry.Email, inquiry.GetProperty<string>(Recipient), StringComparison.OrdinalIgnoreCase);

	private static void SetState(AdmissionInquiry inquiry, string status, DateTime? next = null)
	{
		inquiry.SetProperty(Status, status);
		inquiry.SetProperty(NextAttemptAt, next);
	}
}
