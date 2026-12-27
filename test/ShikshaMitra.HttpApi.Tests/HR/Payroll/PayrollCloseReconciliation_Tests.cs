using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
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
using Xunit.Abstractions;
using static ShikshaMitra.HR.Payroll.EsiPayrollWorkflowScenario;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
[Trait("Database", "PostgreSQL")]
public partial class PayrollCloseReconciliation_Tests(ITestOutputHelper output)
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

		var captures = new List<double>();
		using var listener = new MeterListener();
		listener.InstrumentPublished = (instrument, source) =>
		{
			if (instrument.Meter.Name == "ShikshaMitra.HR.Payroll" && instrument.Name == "payroll.payslip.notification.capture.duration")
				source.EnableMeasurementEvents(instrument);
		};
		listener.SetMeasurementEventCallback<double>((_, seconds, _, _) => captures.Add(seconds));
		listener.Start();
		var original = await CloseAsync(first, 19999, 150, 650, 19649, isRetry: true);
		captures.ShouldHaveSingleItem();
		await CloseAsync(second, 20001, 151, 651, 19527, isRetry: false);
		captures.Count.ShouldBe(2);
		output.WriteLine($"PERFORMANCE: payslip notification capture first={captures[0]:F3}s second={captures[1]:F3}s");
		var preserved = await api.GetByteArrayAsync($"/api/payroll/payslip-documents/{original.Id}/pdf");
		Convert.ToHexString(SHA256.HashData(preserved)).ShouldBe(original.Sha256);
		factory.Messages.Count.ShouldBe(2);

		async Task<PayslipDocumentDto> CloseAsync(DateTime month, int gross, int esi, int employerEsi, int net, bool isRetry)
		{
			await workflow.SeedAttendanceAsync(employee.Id, month);
			if (month == second)
			{
				var before = await workflow.CalculateWithTdsReviewAsync(month, employee.Id);
				await workflow.ReviewAsync(before.Id, employee.Id, month);
				await RequireSuccess(await api.PostAsJsonAsync("/api/payroll/run/adjustments", new
				{
					month = month.ToString("yyyy-MM"), employeeId = employee.Id, name = "Advance recovery",
					amount = 123, isEarning = false, reason = "Synthetic prior advance"
				}));
				var stale = await workflow.LockAsync(before.Id, employee.Id, month);
				await stale.ShouldRejectAsync(HRErrorCodes.PayrollPreviewStale, HttpStatusCode.Conflict);
			}

			var preview = await workflow.CalculateWithTdsReviewAsync(month, employee.Id);
			var item = await workflow.EmployeeAsync(preview.Id, employee.Id);
			if (month == second) item.PreviousMonthNetPay.ShouldBe(19649);
			item.GrossSalary.ShouldBe(gross);
			item.EmployeeStateInsuranceWages.ShouldBe(gross);
			item.EmployerContributionTotal.ShouldBe(employerEsi);
			item.TotalDeduction.ShouldBe(gross - net);
			item.NetPay.ShouldBe(net);
			await workflow.ReviewAsync(preview.Id, employee.Id, month);
			var bankId = await RaceClosesAsync(factory, api, month, preview.Id, employee.Id, isRetry);

			var query = $"employeeId={employee.Id}&monthYear={month:yyyy-MM}";
			var slip = (await api.GetFromJsonAsync<SalarySlipResponse>($"/api/payroll/salary-slips?{query}"))!;
			slip.Status.ShouldBe("Finalized");
			slip.GrossSalary.ShouldBe(gross);
			slip.Deductions.Single(x => x.Name.Contains("ESI", StringComparison.OrdinalIgnoreCase)).Amount.ShouldBe(esi);
			slip.Deductions.Single(x => x.Name.Contains("Professional Tax", StringComparison.OrdinalIgnoreCase)).Amount.ShouldBe(200);
			if (month == second) slip.Deductions.Single(x => x.Name == "Advance recovery").Amount.ShouldBe(123);
			slip.TotalDeduction.ShouldBe(gross - net);
			slip.NetPay.ShouldBe(net);
			var document = await VerifyDeliveryAsync(factory, api, query);
			await ReconcileAsync(factory, api, month, document, bankId, net, confirm: month == first);
			return document;
		}
	}

	private static async Task<Guid> RaceClosesAsync(PayslipPostgresTestFactory factory, HttpClient api, DateTime month,
		Guid previewRunId, Guid employeeId, bool isRetry)
	{
		const string url = "/api/payroll/run";
		var key = Guid.NewGuid();
		var competitor = isRetry ? key : Guid.NewGuid();
		var bankAccountId = await PayrollTestHelper.CreatePayrollBankForMonthAsync(factory, api, month);
		Task<HttpResponseMessage> Close(Guid operationId) => api.PostAsJsonAsync(url, new
		{
			month = month.ToString("yyyy-MM"), operationId, previewRunId, employeeIds = new[] { employeeId }, bankAccountId
		});

		factory.Barrier.Arm("INSERT INTO \"HR_PayslipDocuments\"");
		var first = Close(key);
		Task<HttpResponseMessage> overlapping;
		Task<HttpResponseMessage> receiptDuringClose;
		try
		{
			var reached = factory.Barrier.Reached;
			if (await Task.WhenAny(reached, first).WaitAsync(TimeSpan.FromSeconds(20)) == first)
			{
				await RequireSuccess(await first);
				throw new InvalidOperationException("Payroll closed without reaching the payslip insert.");
			}
			await reached;
			factory.Barrier.Observe("HR_PayrollMonthLocks", 2);
			overlapping = Close(competitor);
			await factory.Barrier.Observed.WaitAsync(TimeSpan.FromSeconds(10));
			overlapping.IsCompleted.ShouldBeFalse();
			receiptDuringClose = api.GetAsync($"{url}/locks/{key}");
		}
		finally
		{
			factory.Barrier.Release();
		}

		await Task.WhenAll(first, overlapping, receiptDuringClose).WaitAsync(TimeSpan.FromSeconds(40));
		var winner = await first;
		await RequireSuccess(winner);
		var body = await winner.Content.ReadAsStringAsync();
		using var lookup = await receiptDuringClose;
		lookup.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await lookup.Content.ReadAsStringAsync()).ShouldBe(body);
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
			await other.ShouldRejectAsync(HRErrorCodes.PayrollAlreadyLocked);
			(await api.GetAsync($"{url}/locks/{competitor}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		}
		return bankAccountId;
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
