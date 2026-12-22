using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Shouldly;
using NSubstitute;
using Microsoft.Extensions.Logging;
using Xunit;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.MultiTenancy;
using ShikshaMitra.Infrastructure.Auth;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
public class PayslipDocumentApi_Tests
{
	[PayrollRegistrationPostgresFact]
	public async Task Issued_document_keeps_bank_facts_and_pdf_after_employee_bank_change()
	{
		using var factory = new PayslipPostgresTestFactory();
		var workflow = new EsiPayrollWorkflowScenario(factory);
		var client = workflow.Api;
		var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		await PayrollTestHelper.SetSchoolProfileForTestAsync(factory, "Synthetic School", "Test Road, Ahmedabad, Gujarat");
		var initialSettings = (await client.GetFromJsonAsync<PayslipSettingsDto>("/api/payroll/payslip-settings", json))!;
		initialSettings.AutomaticEmail = false;
		initialSettings.IdempotencyKey = Guid.NewGuid();
		await EsiPayrollWorkflowScenario.RequireSuccess(await client.PutAsJsonAsync("/api/payroll/payslip-settings", initialSettings, json));
		var now = DateTime.UtcNow;
		var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(client, "PayslipDocument", dateOfJoining: month);
		await workflow.ConfigureAsync(true);
		await workflow.EnrollAsync(employee.Id, "1234567890");
		var revision = await workflow.SaveCompensationAsync(employee.Id, month, "GROSS", 10000m);
		var payrollUrl = $"/api/employees/{employee.Id}/payroll";
		var payroll = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BankName = "State Bank of India",
				BranchName = "Main Branch",
				AccountHolderName = "Synthetic Payslip Employee",
				AccountNumber = "1234567890",
				IfscCode = "SBIN0001234"
			},
			SalaryDetails = new SalaryDetailsContract
			{
				QuotedSalaryBasis = "GROSS",
				QuotedMonthlyAmount = revision.QuotedMonthlyAmount,
				SourceSalaryTemplateId = revision.SourceSalaryTemplateId,
				SourceSalaryTemplateVersionId = revision.SourceSalaryTemplateVersionId,
				SourceSalaryTemplateVersion = revision.SourceSalaryTemplateVersion,
				SalaryGeneratedAt = revision.SavedAt
			}
		};
		await EsiPayrollWorkflowScenario.RequireSuccess(await client.PutAsJsonAsync(payrollUrl, payroll, json));
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.ActivateAsync(employee.Id));
		await workflow.SeedAttendanceAsync(employee.Id, month);
		var run = await workflow.CalculateAsync(month);
		await workflow.ReviewAsync(run.Id, employee.Id, month);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.LockAsync(run.Id, employee.Id, month));

		var query = $"employeeId={employee.Id}&monthYear={month:yyyy-MM}";
		var documentUrl = $"/api/payroll/salary-slips?{query}";
		var pdfUrl = $"/api/payroll/salary-slips/pdf?{query}";
		var before = (await client.GetFromJsonAsync<SalarySlipResponse>(documentUrl, json))!;
		before.Status.ShouldBe("Finalized");
		before.MaskedAccountNumber.ShouldEndWith("7890");
		var pdfBefore = await client.GetByteArrayAsync(pdfUrl);
		payroll.BankDetails.AccountNumber = "9876543210";
		await EsiPayrollWorkflowScenario.RequireSuccess(await client.PutAsJsonAsync(payrollUrl, payroll, json));
		var employeePayroll = (await client.GetFromJsonAsync<EmployeePayrollResponse>(payrollUrl, json))!;
		employeePayroll.BankDetails!.AccountNumber.ShouldBe("9876543210");
		var after = (await client.GetFromJsonAsync<SalarySlipResponse>(documentUrl, json))!;
		var pdfAfter = await client.GetByteArrayAsync(pdfUrl);
		var artifacts = Environment.GetEnvironmentVariable("PAYSLIP_VERIFY_ARTIFACTS");
		if (!string.IsNullOrWhiteSpace(artifacts))
		{
			Directory.CreateDirectory(artifacts);
			await File.WriteAllBytesAsync(Path.Combine(artifacts, "issued-before-bank-change.pdf"), pdfBefore);
			await File.WriteAllBytesAsync(Path.Combine(artifacts, "issued-after-bank-change.pdf"), pdfAfter);
		}
		after.ShouldSatisfyAllConditions(
			() => after.MaskedAccountNumber.ShouldBe(before.MaskedAccountNumber),
			() => after.SlipNumber.ShouldBe(before.SlipNumber),
			() => after.NetPay.ShouldBe(before.NetPay),
			() => Convert.ToHexString(SHA256.HashData(pdfAfter)).ShouldBe(Convert.ToHexString(SHA256.HashData(pdfBefore))));

		var versionsUrl = $"/api/payroll/payslip-documents?{query}";
		var versions = (await client.GetFromJsonAsync<List<PayslipDocumentDto>>(versionsUrl, json))!;
		versions.Count.ShouldBe(1);
		var issued = versions.Single();
		issued.Sha256.ShouldBe(Convert.ToHexString(SHA256.HashData(pdfBefore)));
		issued.IsCurrent.ShouldBeTrue();
		var settingsUrl = "/api/payroll/payslip-settings";
		await PayrollTestHelper.SetSchoolProfileForTestAsync(factory, "Updated Synthetic School", "Different synthetic address");
		var settings = (await client.GetFromJsonAsync<PayslipSettingsDto>(settingsUrl, json))!;
		settings.AutomaticEmail.ShouldBeFalse();
		settings.IdempotencyKey = Guid.NewGuid();
		await EsiPayrollWorkflowScenario.RequireSuccess(await client.PutAsJsonAsync(settingsUrl, settings, json));
		Convert.ToHexString(SHA256.HashData(await client.GetByteArrayAsync(pdfUrl))).ShouldBe(issued.Sha256);

		var send = new SendPayslipDto { DocumentId = issued.Id, IdempotencyKey = Guid.NewGuid() };
		var response = await client.PostAsJsonAsync("/api/payroll/payslip-deliveries", send, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		var delivery = (await response.Content.ReadFromJsonAsync<PayslipDeliveryDto>(json))!;
		var duplicate = await client.PostAsJsonAsync("/api/payroll/payslip-deliveries", send, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(duplicate);
		(await duplicate.Content.ReadFromJsonAsync<PayslipDeliveryDto>(json))!.Id.ShouldBe(delivery.Id);
		async Task ExecuteDeliveryAsync(Guid id)
		{
			using var scope = factory.Services.CreateScope();
			await scope.ServiceProvider.GetRequiredService<PayslipDeliveryBackgroundJob>().ExecuteAsync(new PayslipDeliveryJobArgs
			{ TenantId = Guid.Parse(TestAuthHandler.TestTenantId), DeliveryId = id });
		}
		await Task.WhenAll(ExecuteDeliveryAsync(delivery.Id), ExecuteDeliveryAsync(delivery.Id));
		factory.Messages.Count.ShouldBe(1);
		factory.Messages.Single().Recipient.ShouldBe(issued.RecipientEmail);
		Convert.ToHexString(SHA256.HashData(factory.Messages.Single().Pdf)).ShouldBe(issued.Sha256);
		var historyUrl = $"/api/payroll/payslip-deliveries?salarySlipId={issued.SalarySlipId}";
		(await client.GetFromJsonAsync<List<PayslipDeliveryDto>>(historyUrl, json))!.Single().Status.ShouldBe("PROVIDER_ACCEPTED");

		var future = DateTimeOffset.UtcNow.AddMinutes(10);
		foreach (var paidAt in new[] { future, future.ToOffset(TimeSpan.FromHours(5.5)) })
		{
			var rejected = await client.PostAsJsonAsync("/api/payroll/payslip-documents/payment",
				new RecordPayslipPaymentDto
				{
					DocumentId = issued.Id,
					IdempotencyKey = Guid.NewGuid(),
					PaidAt = paidAt,
					Reference = "Synthetic future payment"
				}, json);
			rejected.IsSuccessStatusCode.ShouldBeFalse("A future payment must never move finalized payroll into Paid.");
			rejected.StatusCode.ShouldBe(System.Net.HttpStatusCode.BadRequest);
			rejected.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
			using var error = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
			error.RootElement.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.PayslipConflict);
			(await client.GetFromJsonAsync<SalarySlipResponse>(documentUrl, json))!.Status.ShouldBe("Finalized");
			Convert.ToHexString(SHA256.HashData(await client.GetByteArrayAsync(pdfUrl))).ShouldBe(issued.Sha256);
		}
		var payment = new RecordPayslipPaymentDto
		{
			DocumentId = issued.Id,
			IdempotencyKey = Guid.NewGuid(),
			PaidAt = DateTimeOffset.UtcNow.AddMinutes(-1),
			Reference = "Synthetic bank transfer"
		};
		await EsiPayrollWorkflowScenario.RequireSuccess(await client.PostAsJsonAsync("/api/payroll/payslip-documents/payment", payment, json));
		await EsiPayrollWorkflowScenario.RequireSuccess(await client.PostAsJsonAsync("/api/payroll/payslip-documents/payment", payment, json));
		Convert.ToHexString(SHA256.HashData(await client.GetByteArrayAsync(pdfUrl))).ShouldBe(issued.Sha256);
		(await client.GetFromJsonAsync<SalarySlipResponse>(documentUrl, json))!.Status.ShouldBe("Paid");

		var correction = new ReplacePayslipFactsDto { DocumentId = issued.Id, Reason = "Correct recorded bank details", IdempotencyKey = Guid.NewGuid() };
		var replacementResponse = await client.PostAsJsonAsync("/api/payroll/payslip-documents/replace-facts", correction, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(replacementResponse);
		var replacement = (await replacementResponse.Content.ReadFromJsonAsync<PayslipDocumentDto>(json))!;
		replacement.Revision.ShouldBe(2);
		replacement.ReplacesDocumentId.ShouldBe(issued.Id);
		var replacementRetry = await client.PostAsJsonAsync("/api/payroll/payslip-documents/replace-facts", correction, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(replacementRetry);
		(await replacementRetry.Content.ReadFromJsonAsync<PayslipDocumentDto>(json))!.Id.ShouldBe(replacement.Id);
		var corrected = (await client.GetFromJsonAsync<SalarySlipResponse>(documentUrl, json))!;
		corrected.MaskedAccountNumber.ShouldEndWith("3210");
		corrected.NetPay.ShouldBe(before.NetPay);
		corrected.Status.ShouldBe("Paid");
		Convert.ToHexString(SHA256.HashData(await client.GetByteArrayAsync($"/api/payroll/payslip-documents/{issued.Id}/pdf"))).ShouldBe(issued.Sha256);
		var oldSend = await client.PostAsJsonAsync("/api/payroll/payslip-deliveries", new SendPayslipDto { DocumentId = issued.Id, IdempotencyKey = Guid.NewGuid() }, json);
		await oldSend.ShouldRejectAsync(HRErrorCodes.PayslipConflict);
		factory.FailEmail = true;
		var resendResponse = await client.PostAsJsonAsync("/api/payroll/payslip-deliveries", new SendPayslipDto { DocumentId = replacement.Id, IdempotencyKey = Guid.NewGuid() }, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(resendResponse);
		var resend = (await resendResponse.Content.ReadFromJsonAsync<PayslipDeliveryDto>(json))!;
		await ExecuteDeliveryAsync(resend.Id);
		await ExecuteDeliveryAsync(resend.Id);
		factory.Messages.Count.ShouldBe(1);
		(await client.GetFromJsonAsync<List<PayslipDeliveryDto>>(historyUrl, json))!.Single(x => x.Id == resend.Id).Status.ShouldBe("UNCERTAIN");
		var logs = factory.DeliveryLogger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.Log))
			.Select(call => call.GetArguments()).ToList();
		var outcomes = logs.Where(args => Equals(args[0], LogLevel.Information)).Select(args => {
			args[3].ShouldBeNull();
			return ((IEnumerable<KeyValuePair<string, object?>>)args[2]!).ToDictionary(pair => pair.Key, pair => pair.Value);
		}).ToList();
		outcomes.Count.ShouldBe(2);
		outcomes[0]["DeliveryStatus"].ShouldBe("PROVIDER_ACCEPTED");
		outcomes[0]["DeliveryCategory"].ShouldBe("NONE");
		outcomes[1]["DeliveryStatus"].ShouldBe("UNCERTAIN");
		outcomes[1]["DeliveryCategory"].ShouldBe("SEND_OUTCOME_UNKNOWN");
		foreach (var outcome in outcomes)
		{
			outcome.Keys.Order().ShouldBe(new[] { "Automatic", "DeliveryCategory", "DeliveryStatus", "ElapsedMs", "{OriginalFormat}" }.Order());
			outcome["Automatic"].ShouldBe(false);
			((double)outcome["ElapsedMs"]!).ShouldBeGreaterThanOrEqualTo(0);
		}
		var transportWarnings = logs.Where(args => Equals(args[0], LogLevel.Warning)).ToList();
		transportWarnings.Count.ShouldBe(1);
		transportWarnings[0][0].ShouldBe(LogLevel.Warning);
		var warning = transportWarnings[0][2]?.ToString() ?? throw new InvalidOperationException("A sanitized warning is required.");
		warning.ShouldBe("Payslip email transport failed with SmtpException.");
		warning.ShouldNotContain("protected-provider-details");
		transportWarnings[0][3].ShouldBeNull("The raw exception must not be attached to a log record.");

		using var denied = factory.CreateClient();
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "__none__");
		foreach (var url in new[] { versionsUrl, historyUrl, settingsUrl, $"/api/payroll/payslip-documents/{issued.Id}/pdf" })
			(await denied.GetAsync(url)).StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
		(await denied.PostAsJsonAsync("/api/payroll/payslip-deliveries", send, json)).StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
		(await denied.PostAsJsonAsync("/api/payroll/payslip-documents/payment", payment, json)).StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
		(await denied.PostAsJsonAsync("/api/payroll/payslip-documents/replace-facts", correction, json)).StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
		(await denied.PutAsJsonAsync(settingsUrl, settings, json)).StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
		using var host = factory.CreateClient();
		host.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, "host");
		await host.GetAsync($"/api/payroll/payslip-documents/{issued.Id}/pdf").ShouldDenyWithoutDataAsync("%PDF-");
		await host.GetAsync(historyUrl).ShouldDenyWithoutDataAsync("documentId");
		using var otherTenant = await factory.CreateOtherSchoolAdminAsync();
		await otherTenant.GetAsync($"/api/payroll/payslip-documents/{issued.Id}/pdf").ShouldDenyWithoutDataAsync("%PDF-");
		await otherTenant.GetAsync(historyUrl).ShouldDenyWithoutDataAsync("documentId");
		using var outsideScope = factory.CreateClient();
		outsideScope.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		outsideScope.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
		await outsideScope.GetAsync($"/api/payroll/payslip-documents/{issued.Id}/pdf").ShouldRejectAsync(HRErrorCodes.TakeAttendanceMediumStageOutOfScope, System.Net.HttpStatusCode.Forbidden);
		using var anonymous = factory.CreateClient();
		anonymous.DefaultRequestHeaders.Add("X-Skip-Auth", "true");
		(await anonymous.GetAsync($"/api/payroll/payslip-documents/{issued.Id}/pdf")).StatusCode.ShouldBe(System.Net.HttpStatusCode.Unauthorized);
	}
}
