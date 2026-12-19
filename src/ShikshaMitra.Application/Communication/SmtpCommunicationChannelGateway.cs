using System;
using System.IO;
using System.Net.Mail;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Emailing;

namespace ShikshaMitra.Communication;

/// <summary>Uses the school's existing ABP SMTP settings when the enabled provider is named SMTP.</summary>
public class SmtpCommunicationChannelGateway(IEmailSender emails, AnnouncementSmtpSender? announcementSender = null) : ICommunicationChannelGateway, ITransientDependency
{
	public bool CanHandle(CommunicationChannelType channel, string providerName) =>
		channel == CommunicationChannelType.Email && string.Equals(providerName?.Trim(), "SMTP", StringComparison.OrdinalIgnoreCase);

	public async Task<CommunicationSendResult> SendAsync(CommunicationSendRequest request)
	{
		try
		{
			var isBodyHtml = !string.IsNullOrWhiteSpace(request.HtmlBody);
			var body = isBodyHtml ? request.HtmlBody! :
				string.IsNullOrWhiteSpace(request.LinkUrl) ? request.Body : request.Body + "\n\n" + request.LinkUrl;
			if (request.AnnouncementDueAt.HasValue || request.Attachments.Count > 0)
			{
				using var message = new MailMessage();
				message.To.Add(request.Destination);
				message.Subject = request.Subject ?? string.Empty;
				message.Body = body;
				message.IsBodyHtml = isBodyHtml;
				foreach (var file in request.Attachments)
					message.Attachments.Add(new Attachment(new MemoryStream(file.Content, writable: false), file.FileName, file.ContentType));
				if (request.AnnouncementDueAt is { } dueAt)
					await (announcementSender ?? throw new InvalidOperationException("Announcement SMTP transport is unavailable.")).SendAsync(message, dueAt);
				else
					await emails.SendAsync(message);
			}
			else
				await emails.SendAsync(request.Destination, request.Subject ?? string.Empty, body, isBodyHtml);
			return new CommunicationSendResult
			{
				Status = CommunicationDeliveryStatus.Sent, SentAt = DateTimeOffset.UtcNow,
				ProviderMessageId = $"smtp:{request.CampaignId:N}:{request.RecipientSnapshotId:N}:{request.AttemptNumber}",
				EstimatedCost = 0
			};
		}
		catch (Exception error) when (error is SmtpException net && (int)net.StatusCode >= 400 ||
			error is MailKit.Net.Smtp.SmtpCommandException mailKit && (int)mailKit.StatusCode >= 400)
		{
			return new CommunicationSendResult
			{
				Status = CommunicationDeliveryStatus.Failed,
				ErrorCode = "SMTP_SEND_FAILED",
				ErrorMessage = "The SMTP provider could not accept this email. Review the school's email settings."
			};
		}
		catch (Exception)
		{
			// A disconnect/timeout can occur after acceptance. Do not classify it as a
			// safe retry or expose transport text, which can contain credentials or links.
			return new CommunicationSendResult
			{
				Status = CommunicationDeliveryStatus.Failed,
				ErrorCode = "SMTP_SEND_UNCONFIRMED",
				ErrorMessage = "The email sender's acceptance could not be confirmed. Review delivery history before sending again."
			};
		}
	}
}
