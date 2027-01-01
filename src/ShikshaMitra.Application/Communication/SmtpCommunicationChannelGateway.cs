using System;
using System.IO;
using System.Net.Mail;
using System.Threading.Tasks;
using MailKit.Net.Smtp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Emailing;

namespace ShikshaMitra.Communication;

/// <summary>Uses the school's existing ABP SMTP settings when the enabled provider is named SMTP.</summary>
public class SmtpCommunicationChannelGateway(IEmailSender emails, AnnouncementSmtpSender? announcementSender = null) : ICommunicationChannelGateway, ITransientDependency
{
	internal const string QuotaExceeded = "SMTP_DAILY_QUOTA_EXCEEDED";
	internal const string TemporaryRejection = "SMTP_TEMPORARY_REJECTION";
	internal const string AcceptanceUnconfirmed = "SMTP_SEND_UNCONFIRMED";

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
		catch (SmtpCommandException error) when ((int)error.StatusCode is >= 400 and < 600)
		{
			return request.AnnouncementDueAt.HasValue
				? ClassifyAnnouncementRejection((int)error.StatusCode, error.ErrorCode, error.Message)
				: Rejected("SMTP_SEND_FAILED", "The SMTP provider could not accept this email. Review the school's email settings.");
		}
		catch (System.Net.Mail.SmtpException error) when ((int)error.StatusCode is >= 400 and < 600)
		{
			return request.AnnouncementDueAt.HasValue
				? ClassifyAnnouncementRejection((int)error.StatusCode, null, error.Message)
				: Rejected("SMTP_SEND_FAILED", "The SMTP provider could not accept this email. Review the school's email settings.");
		}
		catch (MailKit.Security.AuthenticationException) when (request.AnnouncementDueAt.HasValue)
		{
			return Rejected("SMTP_AUTHENTICATION_FAILED", "The email provider could not sign in to the school's sending account. Ask an administrator to check the email settings.");
		}
		catch (AnnouncementEmailBeforeSubmissionException error)
		{
			return error.Expired
				? Rejected("ANNOUNCEMENT_EMAIL_WINDOW_ENDED", "The announcement's email delivery window ended before the message could be sent. Retry manually if the notice is still relevant.")
				: Rejected(TemporaryRejection, "The email provider did not respond before the message could be submitted. It can be retried.");
		}
		catch (Exception)
		{
			// A disconnect/timeout can occur after acceptance. Do not classify it as a
			// safe retry or expose transport text, which can contain credentials or links.
			return new CommunicationSendResult
			{
				Status = CommunicationDeliveryStatus.Failed,
				ErrorCode = AcceptanceUnconfirmed,
				ErrorMessage = "The email sender's acceptance could not be confirmed. Review delivery history before sending again."
			};
		}
	}

	internal static CommunicationSendResult ClassifyAnnouncementRejection(int statusCode, SmtpErrorCode? errorCode, string response)
	{
		// Some providers use 550 (normally permanent) to reject every send until the daily quota resets.
		// Match their documented diagnostic without storing or returning the raw response.
		if (statusCode == 550 && response.Contains("5.4.5", StringComparison.Ordinal) &&
			(response.Contains("daily user sending limit exceeded", StringComparison.OrdinalIgnoreCase) ||
			 response.Contains("daily SMTP relay limit exceeded", StringComparison.OrdinalIgnoreCase)))
			return Rejected(QuotaExceeded, "The school's email provider has reached its daily sending limit. Delivery can resume after the limit resets.");

		if (statusCode is >= 400 and < 500)
			return Rejected(TemporaryRejection, "The email provider temporarily declined this email. It can be retried.");

		return statusCode switch
		{
			534 or 535 or 538 => Rejected("SMTP_AUTHENTICATION_FAILED", "The email provider could not sign in to the school's sending account. Ask an administrator to check the email settings."),
			_ when errorCode == SmtpErrorCode.RecipientNotAccepted => Rejected("SMTP_RECIPIENT_REJECTED", "The email provider rejected the recipient's email address. Check that it is correct and can receive messages."),
			_ when errorCode == SmtpErrorCode.SenderNotAccepted => Rejected("SMTP_SENDER_REJECTED", "The email provider rejected the school's sending address. Ask an administrator to check the email settings."),
			_ => Rejected("SMTP_SEND_FAILED", "The email provider rejected the message. Review the recipient address and message before retrying.")
		};
	}

	private static CommunicationSendResult Rejected(string code, string explanation) => new()
	{
		Status = CommunicationDeliveryStatus.Failed,
		ErrorCode = code,
		ErrorMessage = explanation
	};
}
