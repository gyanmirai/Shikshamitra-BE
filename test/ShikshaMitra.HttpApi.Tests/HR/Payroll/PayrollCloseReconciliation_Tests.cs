using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;
using static ShikshaMitra.HR.Payroll.EsiPayrollWorkflowScenario;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
[Trait("Database", "PostgreSQL")]
public class PayrollCloseReconciliation_Tests
{
	[PayrollRegistrationPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Concurrent_closes_issue_once_and_reconcile_two_months_of_esi_tax_and_recovery()
	{
		using var factory = new PayslipPostgresTestFactory();
		var workflow = new EsiPayrollWorkflowScenario(factory);
		var api = workflow.Api;
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		await PayrollTestHelper.SetSchoolProfileForTestAsync(factory, "Synthetic Close School", "Synthetic Road, Ahmedabad, Gujarat");
		await workflow.ConfigureAsync(true);
		const string settingsUrl = "/api/payroll/payslip-settings";
		var settings = (await api.GetFromJsonAsync<PayslipSettingsDto>(settingsUrl))!;
		settings.AutomaticEmail = true;
		settings.IdempotencyKey = Guid.NewGuid();
		await RequireSuccess(await api.PutAsJsonAsync(settingsUrl, settings));

		var now = DateTime.UtcNow;
		var first = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var second = first.AddMonths(1);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(api, "CloseRetry", dateOfJoining: first);
		await workflow.EnrollAsync(employee.Id, "1234567890");
		await workflow.SaveCompensationAsync(employee.Id, first, "GROSS", 19999m);
		await workflow.SaveCompensationAsync(employee.Id, second, "GROSS", 20001m);
		await RequireSuccess(await workflow.ActivateAsync(employee.Id));

		// With PF disabled, Gujarat PT is 200. Round 0.75% employee and 3.25% employer ESI up separately.
		// 19999 - ceil(149.9925) - 200 = 19649. Employer ESI = ceil(649.9675) = 650.
		var original = await CloseAsync(first, 19999, 150, 650, 19649, isRetry: true);
		// 20001 - ceil(150.0075) - 200 - 123 = 19527. Employer ESI = ceil(650.0325) = 651.
		await CloseAsync(second, 20001, 151, 651, 19527, isRetry: false);
		var preserved = await api.GetByteArrayAsync($"/api/payroll/payslip-documents/{original.Id}/pdf");
		Convert.ToHexString(SHA256.HashData(preserved)).ShouldBe(original.Sha256);
		factory.Messages.Count.ShouldBe(2);

		async Task<PayslipDocumentDto> CloseAsync(DateTime month, int gross, int esi, int employerEsi, int net, bool isRetry)
		{
			await workflow.SeedAttendanceAsync(employee.Id, month);
			if (month == second)
			{
				var before = await workflow.CalculateAsync(month);
				await workflow.ReviewAsync(before.Id, employee.Id, month);
				await RequireSuccess(await api.PostAsJsonAsync("/api/payroll/run/adjustments", new
				{
					month = month.ToString("yyyy-MM"), employeeId = employee.Id, name = "Advance recovery",
					amount = 123, isEarning = false, reason = "Synthetic prior advance"
				}));
				var stale = await workflow.LockAsync(before.Id, employee.Id, month);
				stale.IsSuccessStatusCode.ShouldBeFalse();
				(await stale.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayrollPreviewStale);
			}

			var preview = await workflow.CalculateAsync(month);
			var item = await workflow.EmployeeAsync(preview.Id, employee.Id);
			if (month == second) item.PreviousMonthNetPay.ShouldBe(19649);
			item.GrossSalary.ShouldBe(gross);
			item.EmployeeStateInsuranceWages.ShouldBe(gross);
			item.EmployerContributionTotal.ShouldBe(employerEsi);
			item.TotalDeduction.ShouldBe(gross - net);
			item.NetPay.ShouldBe(net);
			await workflow.ReviewAsync(preview.Id, employee.Id, month);
			await RaceClosesAsync(factory, api, month, preview.Id, employee.Id, isRetry);

			var query = $"employeeId={employee.Id}&monthYear={month:yyyy-MM}";
			var slip = (await api.GetFromJsonAsync<SalarySlipResponse>($"/api/payroll/salary-slips?{query}"))!;
			slip.Status.ShouldBe("Finalized");
			slip.GrossSalary.ShouldBe(gross);
			slip.Deductions.Single(x => x.Name.Contains("ESI", StringComparison.OrdinalIgnoreCase)).Amount.ShouldBe(esi);
			slip.Deductions.Single(x => x.Name.Contains("Professional Tax", StringComparison.OrdinalIgnoreCase)).Amount.ShouldBe(200);
			if (month == second) slip.Deductions.Single(x => x.Name == "Advance recovery").Amount.ShouldBe(123);
			slip.TotalDeduction.ShouldBe(gross - net);
			slip.NetPay.ShouldBe(net);
			return await VerifyDeliveryAsync(factory, api, query);
		}
	}

	private static async Task RaceClosesAsync(PayslipPostgresTestFactory factory, HttpClient api, DateTime month,
		Guid previewRunId, Guid employeeId, bool isRetry)
	{
		const string url = "/api/payroll/run";
		var key = Guid.NewGuid();
		var competitor = isRetry ? key : Guid.NewGuid();
		Task<HttpResponseMessage> Close(Guid operationId) => api.PostAsJsonAsync(url, new
		{
			month = month.ToString("yyyy-MM"), operationId, previewRunId, employeeIds = new[] { employeeId }
		});

		// Pause inside issuance with the first lease held. Require another request to hit the lease twice.
		factory.Barrier.Arm("INSERT INTO \"HR_PayslipDocuments\"");
		var first = Close(key);
		Task<HttpResponseMessage> overlapping;
		try
		{
			await factory.Barrier.Reached.WaitAsync(TimeSpan.FromSeconds(20));
			factory.Barrier.Observe("HR_PayrollMonthLocks", 2);
			overlapping = Close(competitor);
			await factory.Barrier.Observed.WaitAsync(TimeSpan.FromSeconds(10));
			overlapping.IsCompleted.ShouldBeFalse();
			(await api.GetAsync($"{url}/locks/{key}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		}
		finally
		{
			factory.Barrier.Release();
		}

		await Task.WhenAll(first, overlapping).WaitAsync(TimeSpan.FromSeconds(40));
		var winner = await first;
		await RequireSuccess(winner);
		var body = await winner.Content.ReadAsStringAsync();
		var result = (await winner.Content.ReadFromJsonAsync<PayrollLockResponse>())!;
		result.EmployeesProcessed.ShouldBe(1);
		result.EmployeesFailed.ShouldBe(0);
		(await api.GetStringAsync($"{url}/locks/{key}")).ShouldBe(body);
		var replay = await Close(key);
		await RequireSuccess(replay);
		(await replay.Content.ReadAsStringAsync()).ShouldBe(body);
		var other = await overlapping;
		if (isRetry)
		{
			await RequireSuccess(other);
			(await other.Content.ReadAsStringAsync()).ShouldBe(body);
		}
		else
		{
			other.IsSuccessStatusCode.ShouldBeFalse();
			(await other.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayrollAlreadyLocked);
			(await api.GetAsync($"{url}/locks/{competitor}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		}
	}

	private static async Task<PayslipDocumentDto> VerifyDeliveryAsync(PayslipPostgresTestFactory factory, HttpClient api, string query)
	{
		var document = (await api.GetFromJsonAsync<List<PayslipDocumentDto>>($"/api/payroll/payslip-documents?{query}"))!.Single();
		var pdf = await api.GetByteArrayAsync($"/api/payroll/salary-slips/pdf?{query}");
		Convert.ToHexString(SHA256.HashData(pdf)).ShouldBe(document.Sha256);
		PayslipPdfTextAssertions.AssertReadable(pdf);
		var history = $"/api/payroll/payslip-deliveries?salarySlipId={document.SalarySlipId}";
		var delivery = (await api.GetFromJsonAsync<List<PayslipDeliveryDto>>(history))!.Single();
		delivery.Automatic.ShouldBeTrue();
		delivery.Status.ShouldBe("QUEUED");
		var count = factory.Messages.Count;
		await Task.WhenAll(DeliverAsync(), DeliverAsync());
		await DeliverAsync();
		var completed = (await api.GetFromJsonAsync<List<PayslipDeliveryDto>>(history))!.Single();
		completed.Id.ShouldBe(delivery.Id);
		completed.Status.ShouldBe("PROVIDER_ACCEPTED");
		factory.Messages.Count.ShouldBe(count + 1);
		var email = factory.Messages.Last();
		email.Recipient.ShouldBe(document.RecipientEmail);
		Convert.ToHexString(SHA256.HashData(email.Pdf)).ShouldBe(document.Sha256);
		return document;

		async Task DeliverAsync()
		{
			using var scope = factory.Services.CreateScope();
			await scope.ServiceProvider.GetRequiredService<PayslipDeliveryBackgroundJob>().ExecuteAsync(
				new PayslipDeliveryJobArgs { TenantId = Tenant, DeliveryId = delivery.Id });
		}
	}
}
