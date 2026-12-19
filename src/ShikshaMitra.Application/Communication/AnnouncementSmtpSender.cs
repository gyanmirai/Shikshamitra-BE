using System;
using System.Net.Mail;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using MimeKit.Utils;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Emailing.Smtp;
using Volo.Abp.MailKit;

namespace ShikshaMitra.Communication;

public sealed class AnnouncementSmtpSender(ISmtpEmailSenderConfiguration configuration,
	IOptions<AbpMailKitOptions> options) : ITransientDependency
{
	public async Task SendAsync(MailMessage mail, DateTimeOffset dueAt)
	{
		var remaining = dueAt - DateTimeOffset.UtcNow;
		if (remaining <= TimeSpan.Zero) throw new OperationCanceledException("Announcement delivery window ended.");
		var maximum = TimeSpan.FromSeconds(30);
		using var timeout = new CancellationTokenSource(remaining < maximum ? remaining : maximum);
		var token = timeout.Token;
		mail.From = new MailAddress(await configuration.GetDefaultFromAddressAsync(),
			await configuration.GetDefaultFromDisplayNameAsync(), Encoding.UTF8);
		mail.SubjectEncoding = mail.BodyEncoding = Encoding.UTF8;
		using var client = new MailKit.Net.Smtp.SmtpClient { Timeout = (int)maximum.TotalMilliseconds };
		var socket = options.Value.SecureSocketOption ?? (await configuration.GetEnableSslAsync()
			? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable);
		await client.ConnectAsync(await configuration.GetHostAsync(), await configuration.GetPortAsync(), socket, token);
		if (!await configuration.GetUseDefaultCredentialsAsync())
			await client.AuthenticateAsync(await configuration.GetUserNameAsync(), await configuration.GetPasswordAsync(), token);
		using var message = MimeMessage.CreateFromMailMessage(mail);
		message.MessageId = MimeUtils.GenerateMessageId();
		await client.SendAsync(message, token);
		// SMTP acceptance is established when SendAsync returns. Dispose closes the connection
		// without waiting indefinitely on a server's QUIT response.
	}
}
