using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using NSubstitute;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Shouldly;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Emailing;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Uow;
using Volo.Abp.Timing;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
public class PayslipDeliveryRetry_Tests
{
	[PayrollRegistrationPostgresFact]
	public async Task Retry_is_durable_bounded_and_limited_to_pre_handoff_connection_failures()
	{
		using var factory = new PayslipPostgresTestFactory();
		var workflow = new EsiPayrollWorkflowScenario(factory);
		var api = workflow.Api;
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		var now = DateTime.UtcNow;
		var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(api, "PayslipRetry", dateOfJoining: month);
		await workflow.ConfigureAsync(true);
		await workflow.EnrollAsync(employee.Id, "1234567890");
		await workflow.SaveCompensationAsync(employee.Id, month, "GROSS", 10000m);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.ActivateAsync(employee.Id));
		await workflow.SeedAttendanceAsync(employee.Id, month);
		var run = await workflow.CalculateAsync(month);
		await workflow.ReviewAsync(run.Id, employee.Id, month);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.LockAsync(run.Id, employee.Id, month));
		var document = (await api.GetFromJsonAsync<List<PayslipDocumentDto>>(
			$"/api/payroll/payslip-documents?employeeId={employee.Id}&monthYear={month:yyyy-MM}"))!.Single();
		const string route = "/api/payroll/payslip-deliveries";
		async Task<Guid> QueueAsync()
		{
			using var response = await api.PostAsJsonAsync(route, new SendPayslipDto
			{ DocumentId = document.Id, IdempotencyKey = Guid.NewGuid() });
			await EsiPayrollWorkflowScenario.RequireSuccess(response);
			return (await response.Content.ReadFromJsonAsync<PayslipDeliveryDto>())!.Id;
		}
		async Task<PayslipDeliveryDto> HistoryAsync(Guid id) =>
			(await api.GetFromJsonAsync<List<PayslipDeliveryDto>>($"{route}?salarySlipId={document.SalarySlipId}"))!.Single(x => x.Id == id);

		var clock = Substitute.For<IClock>();
		clock.Now.Returns(_ => now);
		var calls = 0;
		var sender = Substitute.For<IEmailSender>();
		SocketError? error = SocketError.ConnectionRefused;
		sender.SendAsync(Arg.Any<MailMessage>(), Arg.Any<bool>()).Returns(_ =>
		{
			Interlocked.Increment(ref calls);
			return error.HasValue ? Task.FromException(new SocketException((int)error.Value)) : Task.CompletedTask;
		});
		async Task ExecuteAsync(Guid id)
		{
			using var scope = factory.Services.CreateScope();
			var worker = ActivatorUtilities.CreateInstance<PayslipDeliveryBackgroundJob>(scope.ServiceProvider, clock, sender);
			await worker.ExecuteAsync(new() { TenantId = EsiPayrollWorkflowScenario.Tenant, DeliveryId = id });
		}

		var recovered = await QueueAsync();
		await ExecuteAsync(recovered);
		(await HistoryAsync(recovered)).Status.ShouldBe("QUEUED");
		(await HistoryAsync(recovered)).ErrorCategory.ShouldBe("SEND_RETRY_SCHEDULED");
		using var duplicate = await api.PostAsJsonAsync(route, new SendPayslipDto
		{ DocumentId = document.Id, IdempotencyKey = Guid.NewGuid() });
		duplicate.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		await ExecuteAsync(recovered);
		calls.ShouldBe(1);
		now = now.AddMinutes(2);
		error = null;
		await Task.WhenAll(ExecuteAsync(recovered), ExecuteAsync(recovered));
		(await HistoryAsync(recovered)).Status.ShouldBe("PROVIDER_ACCEPTED");
		(await HistoryAsync(recovered)).ErrorCategory.ShouldBeNull();
		calls.ShouldBe(2);

		var exhausted = await QueueAsync();
		error = SocketError.TryAgain;
		for (var i = 0; i < 4; i++)
		{
			await ExecuteAsync(exhausted);
			now = now.AddMinutes(6);
		}
		(await HistoryAsync(exhausted)).Status.ShouldBe("FAILED");
		(await HistoryAsync(exhausted)).ErrorCategory.ShouldBe("SEND_CONNECTION_FAILED");
		calls.ShouldBe(5);
		using (var scope = factory.Services.CreateScope())
		using (var reads = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false))
		{
			var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var key = exhausted.ToString();
			var jobs = await db.Set<BackgroundJobRecord>().Where(job => job.JobArgs.Contains(key))
				.Select(job => new { job.CreationTime, job.NextTryTime }).ToListAsync();
			jobs.Select(job => Math.Round((job.NextTryTime - job.CreationTime).TotalMinutes)).Order()
				.ShouldBe(new double[] { 0, 1, 5, 31, 31, 31 });
			await reads.CompleteAsync();
		}

		var uncertain = await QueueAsync();
		error = SocketError.ConnectionReset;
		await ExecuteAsync(uncertain);
		now = now.AddHours(1);
		await ExecuteAsync(uncertain);
		(await HistoryAsync(uncertain)).Status.ShouldBe("UNCERTAIN");
		calls.ShouldBe(6);

		error = SocketError.HostNotFound;
		var changed = await QueueAsync();
		await ExecuteAsync(changed);
		var accountUrl = $"/api/employees/{employee.Id}/account-email";
		var current = (await api.GetFromJsonAsync<EmployeeAccountEmailDto>(accountUrl))!;
		await EsiPayrollWorkflowScenario.RequireSuccess(await api.PutAsJsonAsync(accountUrl, new ChangeEmployeeAccountEmailDto
		{
			Email = "changed-retry@test.shikshamitra.local",
			Reason = "Verified replacement for synthetic employee",
			ConfirmEmployeeVerified = true,
			ConcurrencyToken = current.ConcurrencyToken,
			IdempotencyKey = Guid.NewGuid()
		}));
		error = null;
		now = now.AddMinutes(2);
		await ExecuteAsync(changed);
		(await HistoryAsync(changed)).ErrorCategory.ShouldBe("RECIPIENT_CHANGED");
		calls.ShouldBe(7);
	}
}
