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

public class AdmissionInquiryQualificationEmailDispatcher(
	IRepository<AdmissionInquiry, Guid> inquiries, IRepository<AdmissionCycle, Guid> cycles,
	CommunicationAppService communications, IUnitOfWorkManager units, ICurrentTenant tenant) : ITransientDependency
{
	public static bool IsDue(AdmissionInquiry inquiry, DateTime now) =>
		inquiry.GetQualificationEmailDueAt() is { } due && due <= now;

	public async Task DispatchAsync(Guid id)
	{
		Guid campaignId;
		using (var prepare = units.Begin(requiresNew: true, isTransactional: true))
		{
			var inquiry = await inquiries.GetAsync(id);
			if (inquiry.TenantId != tenant.Id || !IsDue(inquiry, DateTime.UtcNow)) return;
			if (inquiry.GetProperty<string>("QualificationEmailStatus") == "Processing")
			{
				// Transport may have succeeded before a process interruption. Never automatically resend it.
				inquiry.SetQualificationEmailState("NeedsReview", "Email delivery was interrupted. Review Communication history before retrying.");
				await inquiries.UpdateAsync(inquiry, false); await prepare.CompleteAsync(); return;
			}
			if (AdmissionInquiryStatusRules.Display(inquiry.Status) != AdmissionInquiryStatus.Interested)
			{
				inquiry.SetQualificationEmailState("Skipped", "Inquiry is no longer Interested.");
				await inquiries.UpdateAsync(inquiry, false); await prepare.CompleteAsync(); return;
			}
			var schoolContact = AdmissionFamilyContactCapture.ReadMainContact(inquiry);
			var recipientEmail = schoolContact != null ? schoolContact.Email : inquiry.Email;
			var previousRecipient = inquiry.GetProperty<string>("QualificationEmailRecipient");
			if (previousRecipient != null && !string.Equals(previousRecipient, recipientEmail, StringComparison.OrdinalIgnoreCase))
			{
				inquiry.SetQualificationEmailState("NeedsReview", "The main school contact changed. Review Communication history before sending again.");
				await inquiries.UpdateAsync(inquiry, false); await prepare.CompleteAsync(); return;
			}
			if (!MailAddress.TryCreate(recipientEmail, out var address) || address.Address != recipientEmail)
			{
				inquiry.SetQualificationEmailState("Skipped", "No valid contact email was captured in the inquiry.");
				await inquiries.UpdateAsync(inquiry, false); await prepare.CompleteAsync(); return;
			}
			var campaign = await communications.PrepareInquiryQualificationAsync(inquiry,
				await cycles.GetAsync(inquiry.AdmissionCycleId), schoolContact);
			campaignId = campaign.Id;
			inquiry.SetProperty("QualificationEmailCampaignId", campaignId);
			inquiry.SetProperty("QualificationEmailRecipient", recipientEmail);
			inquiry.SetQualificationEmailState("Processing", "Qualification email is being processed.", DateTime.UtcNow.AddMinutes(10));
			await inquiries.UpdateAsync(inquiry, false);
			// The optimistic concurrency stamp commits the claim before any transport runs.
			await prepare.CompleteAsync();
		}
		using var delivery = units.Begin(requiresNew: true, isTransactional: true);
		var current = await inquiries.GetAsync(id);
		try
		{
			var currentContact = AdmissionFamilyContactCapture.ReadMainContact(current);
			var currentEmail = currentContact != null ? currentContact.Email : current.Email;
			if (AdmissionInquiryStatusRules.Display(current.Status) != AdmissionInquiryStatus.Interested ||
				!string.Equals(currentEmail, current.GetProperty<string>("QualificationEmailRecipient"), StringComparison.OrdinalIgnoreCase))
			{
				current.SetQualificationEmailState("Skipped", "Inquiry interest or contact email changed before delivery.");
				await inquiries.UpdateAsync(current, false); await delivery.CompleteAsync(); return;
			}
			var campaign = await communications.PublishInquiryQualificationAsync(campaignId, id);
			var status = campaign.Status switch
			{
				CommunicationCampaignStatus.PendingApproval => "PendingApproval",
				CommunicationCampaignStatus.Sent => "Sent",
				CommunicationCampaignStatus.Failed or CommunicationCampaignStatus.PartiallyFailed => "Failed",
				CommunicationCampaignStatus.Cancelled => "Skipped",
				_ => "Queued"
			};
			current.SetQualificationEmailState(status, status switch
			{
				"PendingApproval" => "Qualification email is awaiting Communication approval.",
				"Failed" => "Email delivery failed or was skipped. Review Communication delivery history.",
				"Skipped" => "Qualification email was cancelled in Communication.",
				_ => "Qualification email handed to Communication."
			}, DateTime.UtcNow.AddMinutes(5));
		}
		catch (BusinessException error) when (error.Code is "Communication:ProviderMissing" or "Communication:ApprovalRequired")
		{
			current.SetQualificationEmailState(error.Code == "Communication:ApprovalRequired" ? "PendingApproval" : "Pending",
				"Qualification email is waiting for Communication provider or approval settings.", DateTime.UtcNow.AddMinutes(5));
		}
		catch (Exception)
		{
			current.SetQualificationEmailState("NeedsReview", "Email delivery could not complete. Review Communication history before retrying.");
		}
		await inquiries.UpdateAsync(current, false); await delivery.CompleteAsync();
	}
}
