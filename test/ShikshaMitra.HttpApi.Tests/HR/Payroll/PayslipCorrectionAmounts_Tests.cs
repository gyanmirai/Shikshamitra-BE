using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public sealed class PayslipCorrectionAmountsFactAttribute : FactAttribute
{
	public PayslipCorrectionAmountsFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PayslipCorrectionAmountsTestFactory.Variable)))
			Skip = $"Set {PayslipCorrectionAmountsTestFactory.Variable} to a fresh disposable loopback payroll_tests_* database.";
	}
}

public sealed class PayslipCorrectionAmountsTestFactory : PayslipPostgresTestFactory
{
	internal const string Variable = "PAYROLL_CORRECTION_AMOUNTS_TEST_POSTGRES";
	protected override string ConnectionVariable => Variable;
}

/// <summary>The class shares one database. Each test creates its own staff member and bank account.</summary>
[Trait("Database", "PostgreSQL")]
[Collection(ApiTestCollection.Name)]
public partial class PayslipCorrectionAmounts_Tests(PayslipCorrectionAmountsTestFactory factory)
	: IClassFixture<PayslipCorrectionAmountsTestFactory>
{
	private const string Corrections = "/api/payroll/payslip-corrections";
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
	private static readonly DateTime Month = new(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
	private readonly EsiPayrollWorkflowScenario workflow = new(factory);
	private HttpClient Api => workflow.Api;

	[PayslipCorrectionAmountsFact]
	public async Task Reissued_attendance_correction_updates_the_payroll_expense()
	{
		var issued = await IssueAsync("ExpenseAttendance");
		(await PayrollExpenseAsync(issued.BankId)).ShouldBe(issued.NetPay);

		var draft = await StartAsync(issued);
		draft.Attendance.First(IsPresentWeekday).Status = EmployeeAttendanceStatusType.FullDayLeave;
		var applied = await ApplyAsync(await ReviewAsync(await CalculateAsync(draft)));

		applied.Candidate!.NetPay.ShouldBeLessThan(issued.NetPay);
		(await PayrollExpenseAsync(issued.BankId)).ShouldBe(applied.Candidate.NetPay);
	}

	private sealed record IssuedPayslip(Guid EmployeeId, Guid BankId, Guid AcademicYearId, PayslipDocumentDto Document, decimal NetPay);

	private async Task<IssuedPayslip> IssueAsync(string name, decimal openingBalance = 1_000_000m, decimal salary = 30000m,
		bool esi = false, bool recordNoTds = false, params (string Name, decimal Amount, bool IsEarning)[] lines)
	{
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		await workflow.ConfigureAsync(esi);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Api, name, dateOfJoining: Month);
		if (esi) await workflow.EnrollAsync(employee.Id, "1234567890");
		await workflow.SaveCompensationAsync(employee.Id, Month, "GROSS", salary);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.ActivateAsync(employee.Id));
		await workflow.SeedAttendanceAsync(employee.Id, Month);
		foreach (var line in lines)
		{
			var preparation = await workflow.CalculateAsync(Month);
			await workflow.ReviewAsync(preparation.Id, employee.Id, Month);
			await EsiPayrollWorkflowScenario.RequireSuccess(await Api.PostAsJsonAsync("/api/payroll/run/adjustments", new
			{
				month = Month.ToString("yyyy-MM"), employeeId = employee.Id, name = line.Name, amount = line.Amount,
				isEarning = line.IsEarning, isManualSalaryTds = line.Name == "TDS", reason = "Synthetic one-off amount"
			}, Json));
		}
		var run = await workflow.CalculateAsync(Month);
		if (recordNoTds)
		{
			await EsiPayrollWorkflowScenario.RequireSuccess(await Api.PostAsJsonAsync("/api/payroll/run/tds-decisions", new
			{
				Month = Month.ToString("yyyy-MM"), EmployeeId = employee.Id, Reason = "Verified synthetic annual certificate"
			}, Json));
			run = await workflow.CalculateAsync(Month);
		}
		await workflow.ReviewAsync(run.Id, employee.Id, Month);

		var yearId = Guid.Empty;
		await InTenantAsync(async services => yearId = (await services.GetRequiredService<PayrollCalendarResolver>()
			.ResolveAsync(Month.Year, Month.Month)).AcademicYearId!.Value);
		var bankId = await PayrollTestHelper.CreatePayrollBankAsync(Api, yearId, openingBalance);
		await EsiPayrollWorkflowScenario.RequireSuccess(await Api.PostAsJsonAsync("/api/payroll/run", new
		{
			month = Month.ToString("yyyy-MM"), previewRunId = run.Id, employeeIds = new[] { employee.Id }, bankAccountId = bankId
		}, Json));
		var document = await CurrentDocumentAsync(employee.Id);
		return new(employee.Id, bankId, yearId, document, (await workflow.EmployeeAsync(run.Id, employee.Id)).NetPay);
	}

	private async Task<decimal> PayrollExpenseAsync(Guid bankId) => (await PayrollEntriesAsync(bankId)).Sum(x => x.Amount);

	private async Task<List<Transaction>> PayrollEntriesAsync(Guid bankId)
	{
		List<Transaction> entries = [];
		await InTenantAsync(async services => entries = await services.GetRequiredService<IRepository<Transaction, Guid>>()
			.GetListAsync(x => x.BankAccountId == bankId && x.SourceKey != null && x.SourceKey.StartsWith("payroll:")));
		return entries;
	}

	private async Task<PayslipDocumentDto> CurrentDocumentAsync(Guid employeeId) =>
		(await Api.GetFromJsonAsync<List<PayslipDocumentDto>>(
			$"/api/payroll/payslip-documents?employeeId={employeeId}&monthYear={Month:yyyy-MM}", Json))!.Single(x => x.IsCurrent);

	private async Task<PayslipCorrectionDto> StartAsync(IssuedPayslip issued) =>
		await SendAsync(Corrections, new StartPayslipCorrectionDto
		{ DocumentId = (await CurrentDocumentAsync(issued.EmployeeId)).Id, IdempotencyKey = Guid.NewGuid(), Reason = "Synthetic amount correction" });

	private Task<PayslipCorrectionDto> CalculateAsync(PayslipCorrectionDto draft, List<PayslipCorrectionLineDto>? lines = null) =>
		SendAsync($"{Corrections}/{draft.Id}/calculate", Calculation(draft, lines));

	private Task<HttpResponseMessage> TryCalculateAsync(PayslipCorrectionDto draft, List<PayslipCorrectionLineDto> lines) =>
		Api.PostAsJsonAsync($"{Corrections}/{draft.Id}/calculate", Calculation(draft, lines), Json);

	private static CalculatePayslipCorrectionDto Calculation(PayslipCorrectionDto draft, List<PayslipCorrectionLineDto>? lines) => new()
	{ ConcurrencyStamp = draft.ConcurrencyStamp, Attendance = draft.Attendance, Adjustments = lines };

	private static List<PayslipCorrectionLineDto> Editable(PayslipCorrectionDto draft) => draft.Adjustments.Where(x => !x.IsSystemGenerated)
		.Select(x => new PayslipCorrectionLineDto
		{
			Id = x.Id, EarningComponentId = x.EarningComponentId, Name = x.Name, Amount = x.Amount,
			IsEarning = x.IsEarning, Reason = x.Reason, Description = x.Description, IsManualSalaryTds = x.SourceType == "MANUAL_SALARY_TDS"
		}).ToList();

	private static PayslipCorrectionLineDto Line(string name, decimal amount, bool isEarning) =>
		new() { Name = name, Amount = amount, IsEarning = isEarning, IsManualSalaryTds = name is "TDS" or "Income Tax", Reason = "Synthetic correction line" };

	private async Task PayAsync(IssuedPayslip issued) => await EsiPayrollWorkflowScenario.RequireSuccess(await PaymentAsync(issued));

	private async Task<HttpResponseMessage> PaymentAsync(IssuedPayslip issued) =>
		await Api.PostAsJsonAsync("/api/payroll/payslip-documents/payment", new RecordPayslipPaymentDto
		{
			DocumentId = (await CurrentDocumentAsync(issued.EmployeeId)).Id, IdempotencyKey = Guid.NewGuid(),
			PaidAt = DateTimeOffset.UtcNow.AddMinutes(-1), Reference = "Synthetic payment"
		}, Json);

	private Task<PayslipCorrectionDto> ReviewAsync(PayslipCorrectionDto calculated) =>
		SendAsync($"{Corrections}/{calculated.Id}/review", Action(calculated));

	private Task<PayslipCorrectionDto> ApplyAsync(PayslipCorrectionDto reviewed) =>
		SendAsync($"{Corrections}/{reviewed.Id}/apply", Action(reviewed));

	private static PayslipCorrectionActionDto Action(PayslipCorrectionDto correction) => new() { ConcurrencyStamp = correction.ConcurrencyStamp };

	private static bool IsPresentWeekday(PayslipCorrectionAttendanceDto day) => day.Status == EmployeeAttendanceStatusType.Present &&
		day.Date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

	private async Task<PayslipCorrectionDto> SendAsync(string url, object body)
	{
		using var response = await Api.PostAsJsonAsync(url, body, Json);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		return (await response.Content.ReadFromJsonAsync<PayslipCorrectionDto>(Json))!;
	}

	private async Task InTenantAsync(Func<IServiceProvider, Task> action)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(EsiPayrollWorkflowScenario.Tenant);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		await action(scope.ServiceProvider);
		await unit.CompleteAsync();
	}
}
