using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Mail;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.Emailing;

namespace ShikshaMitra.HR.Payroll;

public class PayslipPostgresTestFactory : PayrollPostgresTestFactory
{
	protected override bool SeedPayslipSchoolProfile => true;
	protected override string ConnectionVariable => "PAYROLL_REGISTRATION_TEST_POSTGRES";
	public ConcurrentQueue<CapturedPayslipEmail> Messages { get; } = new();
	public bool FailEmail { get; set; }
	public ILogger<PayslipDeliveryBackgroundJob> DeliveryLogger { get; } = Substitute.For<ILogger<PayslipDeliveryBackgroundJob>>();
	private readonly IEmailSender _sender = Substitute.For<IEmailSender>();

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		// The base factory verifies the disposable loopback database and initializes random test keys.
		// Only the explicit browser sequence needs the same pair across the seed, API and verification processes.
		if (Environment.GetEnvironmentVariable("PAYSLIP_BROWSER_FIXTURE") is "seed-browser" or
			"prepare-history-employee" or "prepare-settlement-target" or "create-synthetic-identity" or
			"prepare-synthetic-login-client" or "verify-settlement-result" or "prepare-settlement-attendance")
		{
			var key = Environment.GetEnvironmentVariable("PAYSLIP_BROWSER_HR_KEY");
			var lookup = Environment.GetEnvironmentVariable("PAYSLIP_BROWSER_LOOKUP_KEY");
			if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(lookup))
				throw new InvalidOperationException("Supply both disposable payslip browser keys for this database.");
			Environment.SetEnvironmentVariable("SHIKSHAMITRA_HR_KEY_1", key);
			Environment.SetEnvironmentVariable("SHIKSHAMITRA_HR_LOOKUP_KEY", lookup);
		}
		_sender.SendAsync(Arg.Any<MailMessage>(), Arg.Any<bool>()).Returns(call => CaptureAsync(call.Arg<MailMessage>()));
		builder.ConfigureTestServices(services =>
		{
			services.Replace(ServiceDescriptor.Singleton(_sender));
			services.Replace(ServiceDescriptor.Singleton(DeliveryLogger));
		});
	}

	private async Task CaptureAsync(MailMessage message)
	{
		if (FailEmail) throw new SmtpException("Synthetic provider failure with protected-provider-details marker");
		if (message.To.Count != 1 || message.CC.Count != 0 || message.Bcc.Count != 0 || message.Attachments.Count != 1)
			throw new InvalidOperationException("A payslip email must contain one recipient and one attachment.");
		using var output = new MemoryStream();
		await message.Attachments[0].ContentStream.CopyToAsync(output);
		Messages.Enqueue(new CapturedPayslipEmail(message.To[0].Address,
			message.Attachments[0].Name ?? throw new InvalidOperationException("Attachment filename is required."), output.ToArray()));
	}
}

public record CapturedPayslipEmail(string Recipient, string FileName, byte[] Pdf);
