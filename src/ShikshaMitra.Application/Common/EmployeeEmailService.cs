using System;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.Employees;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Emailing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Common;

/// <summary>
/// Email service for employee-related communications
/// </summary>
public class EmployeeEmailService : IEmployeeEmailService, ITransientDependency
{
	private readonly IEmailSender emailSender;
	private readonly ILogger<EmployeeEmailService> logger;
	private readonly IConfiguration configuration;
	private readonly ICurrentTenant currentTenant;
	private readonly ITenantStore tenantStore;

	public EmployeeEmailService(
		IEmailSender emailSender,
		ILogger<EmployeeEmailService> logger,
		IConfiguration configuration,
		ICurrentTenant currentTenant,
		ITenantStore tenantStore)
	{
		this.emailSender = emailSender;
		this.logger = logger;
		this.configuration = configuration;
		this.currentTenant = currentTenant;
		this.tenantStore = tenantStore;
	}

	public async Task SendWelcomeEmailAsync(string? employeeEmail, string employeeName, EmployeeAccountSetup setup)
	{
		if (string.IsNullOrWhiteSpace(employeeEmail)) return;
		if (currentTenant.Id is not Guid tenantId || setup.TenantId != tenantId)
		{
			logger.LogWarning("Staff setup email suppressed outside the creating school.");
			return;
		}

		try
		{
			var schoolCode = (await tenantStore.FindAsync(tenantId))?.Name;
			if (string.IsNullOrWhiteSpace(schoolCode))
				throw new InvalidOperationException("The employee's school code could not be resolved.");
			var root = configuration["App:ClientUrl"];
			var loginUrl = EmployeeWelcomeEmailLink.Build(root, schoolCode);
			var setupUrl = EmployeeWelcomeEmailLink.BuildSetup(root, setup.UserId, tenantId, setup.ResetToken);
			await emailSender.SendAsync(
				to: employeeEmail,
				subject: "Welcome to ShikshaMitra - Set up your staff account",
				body: BuildWelcomeEmailHtmlBody(employeeName, setup.Username, setupUrl, loginUrl, schoolCode),
				isBodyHtml: true);
		}
		catch (Exception ex)
		{
			// A transport exception can contain the message body, including the setup link.
			logger.LogError("Staff setup email failed for user {UserId} ({FailureType}).",
				setup.UserId, ex.GetType().Name);
		}
	}

	private static string BuildWelcomeEmailHtmlBody(string employeeName, string username, string setupUrl, string loginUrl, string schoolCode)
	{
		var encodedUsername = HtmlEncoder.Default.Encode(username);
		var encodedSetupUrl = HtmlEncoder.Default.Encode(setupUrl);
		var encodedLoginUrl = HtmlEncoder.Default.Encode(loginUrl);
		var encodedSchoolCode = HtmlEncoder.Default.Encode(schoolCode);

		return $@"
		<!DOCTYPE html>
		<html lang='en'>
		<head>
			<meta charset='UTF-8'>
			<meta name='viewport' content='width=device-width, initial-scale=1.0'>
			<style>
				body {{ font-family: Arial, sans-serif; line-height: 1.6; color: #333; }}
				.container {{ max-width: 600px; margin: 0 auto; padding: 20px; border: 1px solid #ddd; border-radius: 5px; }}
				.header {{ background-color: #2c3e50; color: white; padding: 20px; text-align: center; border-radius: 5px 5px 0 0; }}
				.content {{ padding: 20px; background-color: #ecf0f1; }}
				.credentials {{ background-color: #fff; padding: 15px; margin: 15px 0; border-left: 4px solid #3498db; }}
				.credentials p {{ margin: 10px 0; }}
				.label {{ font-weight: bold; color: #2c3e50; }}
				.value {{ color: #e74c3c; font-family: 'Courier New', monospace; overflow-wrap: anywhere; }}
				.warning {{ background-color: #fff3cd; border: 1px solid #ffc107; padding: 10px; margin: 15px 0; border-radius: 3px; }}
				.footer {{ background-color: #34495e; color: white; padding: 15px; text-align: center; font-size: 12px; border-radius: 0 0 5px 5px; }}
				a {{ color: #3498db; text-decoration: none; }}
			</style>
		</head>
		<body>
			<div class='container'>
				<div class='header'>
					<h1>Welcome to ShikshaMitra</h1>
				</div>
				<div class='content'>
					<p>Dear <strong>{HtmlEncoder.Default.Encode(employeeName)}</strong>,</p>
					<p>Your staff account is ready for setup. Choose your own password to sign in.</p>

					<div class='credentials'>
						<p><span class='label'>Username:</span> <span class='value'>{encodedUsername}</span></p>
						<p><span class='label'>School code:</span> <span class='value'>{encodedSchoolCode}</span></p>
					</div>
					<p><a href='{encodedSetupUrl}' style='display:inline-block;padding:12px 18px;background-color:#2c3e50;color:#ffffff;border-radius:4px;font-weight:bold;'>Set your password</a></p>
					<div class='warning'>
						<p>This link expires and works only once. Do not forward this message.</p>
					</div>
					<p>After setup, <a href='{encodedLoginUrl}'>sign in to ShikshaMitra</a> with your school code, username and new password.</p>
					<p>If the link expires, select Forgot password on the sign-in page. Enter your school code and the email address that received this message.</p>
					<p>Best regards,<br/>
					<strong>ShikshaMitra Administration Team</strong></p>
				</div>
				<div class='footer'>
					<p>&copy; 2026 ShikshaMitra. All rights reserved.</p>
					<p>This is an automated email. Please do not reply to this message.</p>
				</div>
			</div>
		</body>
		</html>";
	}
}
