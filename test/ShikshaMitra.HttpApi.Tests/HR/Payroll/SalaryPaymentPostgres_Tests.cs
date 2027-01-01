using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.HR.Payroll;

public sealed class SalaryPaymentPostgresFactAttribute : FactAttribute
{
	public SalaryPaymentPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SalaryPaymentPostgresFactory.Variable)))
			Skip = $"Set {SalaryPaymentPostgresFactory.Variable} to a separate empty, disposable loopback payroll_tests_* database.";
	}
}

public sealed class SalaryPaymentPostgresFactory : PayslipPostgresTestFactory
{
	internal const string Variable = "PAYROLL_SALARY_PAYMENT_TEST_POSTGRES";
	protected override string ConnectionVariable => Variable;
	internal SalaryPageProbe PageProbe { get; } = new();

	protected override void ConfigureTestDatabase(IServiceCollection services)
	{
		base.ConfigureTestDatabase(services);
		services.Configure<AbpDbContextOptions>(options => options.PreConfigure(context =>
			context.DbContextOptions.AddInterceptors(PageProbe)));
	}
}

[Trait("Database", "PostgreSQL")]
[Collection(ApiTestCollection.Name)]
public partial class SalaryPaymentPostgres_Tests(ITestOutputHelper output)
{
	private const string Root = "/api/payroll/salary-payments";
	private const string View = ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View;
	private const string Issue = ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.Add;
	private const string PayrollEdit = ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add;
	private const string StaffEdit = ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit;
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

	[SalaryPaymentPostgresFact]
	public async Task Bank_sheet_and_bulk_payment_follow_issued_payslips_access_and_retry_rules()
	{
		using var factory = new SalaryPaymentPostgresFactory();
		var workflow = new EsiPayrollWorkflowScenario(factory);
		var api = workflow.Api;
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		await PayrollTestHelper.SetSchoolProfileForTestAsync(factory, "Synthetic Payment School", "Test Road, Ahmedabad, Gujarat");
		var settings = (await api.GetFromJsonAsync<PayslipSettingsDto>("/api/payroll/payslip-settings", Json))!;
		settings.AutomaticEmail = false;
		settings.IdempotencyKey = Guid.NewGuid();
		await EsiPayrollWorkflowScenario.RequireSuccess(await api.PutAsJsonAsync("/api/payroll/payslip-settings", settings, Json));
		await workflow.ConfigureAsync(true);
		var month = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var period = month.ToString("yyyy-MM");

		var ready = await CreateStaffAsync("PaymentReady", "1000000001");
		var changed = await CreateStaffAsync("PaymentChanged", "1000000002");
		var noBank = await CreateStaffAsync("PaymentNoBank", "1000000003");
		var correcting = await CreateStaffAsync("PaymentCorrecting", "1000000004");
		var own = await CreateStaffAsync("PaymentOwn", "1000000005");
		var unknown = await CreateStaffAsync("PaymentUnknown", "1000000006");
		await SetBankAsync(ready, "0012345678", "Synthetic, Ready");
		await SetBankAsync(changed, "2222222222", "=1+1");
		await SetBankAsync(correcting, "4444444444", "Synthetic Correcting");
		await SetBankAsync(own, "5555555555", "Synthetic Own");
		Guid[] staff = [ready, changed, noBank, correcting, own, unknown];
		var run = await workflow.CalculateWithTdsReviewAsync(month, staff);
		foreach (var id in staff)
		{
			await workflow.ReviewAsync(run.Id, id, month);
			await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.LockAsync(run.Id, id, month));
		}
		// A different destination can have the same last four digits and IFSC.
		await SetBankAsync(changed, "3333332222", "=1+1");
		await InTenantAsync(factory, async services =>
		{
			var actor = Guid.Parse(TestAuthHandler.TestUserId);
			var users = services.GetRequiredService<IRepository<IdentityUser, Guid>>();
			if (await users.FindAsync(actor) == null)
				await users.InsertAsync(new IdentityUser(actor, "payment-test", "payment-test@example.invalid", EsiPayrollWorkflowScenario.Tenant), autoSave: true);
			var database = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			(await database.Set<Employee>().Where(x => x.Id == own).ExecuteUpdateAsync(x => x.SetProperty(e => e.UserId, actor))).ShouldBe(1);
		});

		var list = await GetAsync(api);
		list.Count.ShouldBe(6);
		Row(ready).ShouldSatisfyAllConditions(
			x => x.SheetIssue.ShouldBeNull(),
			x => x.MaskedAccountNumber!.ShouldEndWith("5678"),
			x => x.MaskedAccountNumber!.ShouldNotContain("0012345678"),
			x => x.IfscCode.ShouldBe("SBIN0001234"),
			x => x.NetPay.ShouldBeGreaterThan(0),
			x => (x.IsPaid || x.BankDetailsChanged || x.IsOwnPayslip || x.CorrectionPending).ShouldBeFalse());
		Row(changed).BankDetailsChanged.ShouldBeTrue();
		Row(noBank).SheetIssue.ShouldBe(SalaryBankSheetIssues.BankDetailsMissing);
		Row(own).IsOwnPayslip.ShouldBeTrue();
		await EsiPayrollWorkflowScenario.RequireSuccess(await api.PostAsJsonAsync("/api/payroll/payslip-corrections",
			new StartPayslipCorrectionDto { DocumentId = Row(correcting).DocumentId, IdempotencyKey = Guid.NewGuid(), Reason = "Synthetic review" }, Json));
		list = await GetAsync(api);
		Row(correcting).SheetIssue.ShouldBe(SalaryBankSheetIssues.CorrectionPending);
		Row(correcting).CorrectionPending.ShouldBeTrue();
		await VerifyPagesAsync(api, period, list);

		// Access: reading needs View, recording needs Add, and the sheet also needs the right to see full account numbers.
		var selection = new List<Guid> { Row(ready).DocumentId, Row(changed).DocumentId, Row(own).DocumentId };
		var sheetInput = Sheet(selection);
		var record = new RecordSalaryPaymentsDto
		{
			MonthYear = period, IdempotencyKey = Guid.NewGuid(), PaidAt = DateTimeOffset.UtcNow.AddMinutes(-5), Reference = "NEFT batch 1",
			DocumentIds = [Row(ready).DocumentId, Row(noBank).DocumentId, Row(correcting).DocumentId, Row(own).DocumentId, Guid.NewGuid()]
		};
		using (var none = Client("__none__"))
		{
			(await none.GetAsync($"{Root}?monthYear={period}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			(await none.PostAsJsonAsync(Root + "/selection", new { monthYear = period })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}
		using (var viewer = Client(View))
		{
			(await GetAsync(viewer)).Count.ShouldBe(6);
			(await SelectionAsync(viewer, new { monthYear = period, documentIds = selection })).TotalCount.ShouldBe(3);
			(await viewer.PostAsJsonAsync(Root + "/record", record, Json)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			(await viewer.PostAsJsonAsync(Root + "/bank-sheet", sheetInput, Json)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}
		using (var writer = Client(Issue))
			(await writer.PostAsJsonAsync(Root + "/record", record, Json)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		foreach (var partial in new[] { $"{View},{Issue}", $"{View},{Issue},{PayrollEdit}", $"{View},{Issue},{StaffEdit}", $"{View},{PayrollEdit},{StaffEdit}" })
			using (var limited = Client(partial))
				(await limited.PostAsJsonAsync(Root + "/bank-sheet", sheetInput, Json)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using (var stranger = Client($"{View},{Issue},{PayrollEdit},{StaffEdit}", tenant: Guid.NewGuid()))
		{
			(await stranger.GetAsync($"{Root}?monthYear={period}")).IsSuccessStatusCode.ShouldBeFalse();
			(await stranger.PostAsJsonAsync(Root + "/record", record, Json)).IsSuccessStatusCode.ShouldBeFalse();
		}
		(await AuditCountAsync("revealed", " salary bank sheet.")).ShouldBe(0);

		// Someone who cannot be paid by bank transfer must not be dropped silently.
		foreach (var blocked in new[] { noBank, correcting })
			await ShouldFailAsync(await api.PostAsJsonAsync(Root + "/bank-sheet",
				new CreateSalaryBankSheetDto { MonthYear = period, DocumentIds = [Row(ready).DocumentId, Row(blocked).DocumentId] }, Json),
				HRErrorCodes.SalaryBankSheetChanged);
		var export = Root + "/bank-sheet";
		await ShouldFailAsync(await api.PostAsJsonAsync(export, new { monthYear = period, documentIds = selection }), HRErrorCodes.SalaryBankSheetChanged);
		sheetInput.ConfirmChangedDetails = false;
		await ShouldFailAsync(await api.PostAsJsonAsync(export, sheetInput), HRErrorCodes.SalaryBankSheetChanged);
		sheetInput.ConfirmChangedDetails = true;
		await SetBankAsync(changed, "9999992222", "=1+1");
		await ShouldFailAsync(await api.PostAsJsonAsync(export, sheetInput), HRErrorCodes.SalaryBankSheetChanged);
		list = await GetAsync(api);
		sheetInput = Sheet(selection);
		await EsiPayrollWorkflowScenario.RequireSuccess(await api.PatchAsJsonAsync(
			$"/api/employees/{changed}/payroll/profile-details", new EmployeePayrollProfileDetailsPatch
			{
				BankDetails = new()
				{
					BankName = "State Bank of India", BranchName = "Main Branch", AccountHolderName = "Updated holder",
					AccountNumber = "9999992222", IfscCode = "SBIN0001234"
				}
			}));
		var profile = $"/api/employees/{changed}/payroll";
		var pending = await api.GetFromJsonAsync<EmployeePayrollResponse>(profile, Json);
		pending!.BankDetails!.AccountHolderName.ShouldBe("=1+1");
		pending.PendingBankReview!.Proposed.AccountHolderName.ShouldBe("Updated holder");
		var decision = $"{profile}/bank-changes/{pending.PendingBankReview.Id}/decision";
		(await api.PostAsJsonAsync(decision, true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var unassigned = factory.CreateClient();
		unassigned.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		(await unassigned.PostAsJsonAsync(decision, true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var reviewer = await ShikshaMitra.HR.Employees.PayrollBankTest.CreateReviewerAsync(factory);
		(await reviewer.PostAsJsonAsync(decision, true)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
		(await reviewer.PostAsJsonAsync(decision, true)).IsSuccessStatusCode.ShouldBeFalse();
		var approved = await api.GetFromJsonAsync<EmployeePayrollResponse>(profile, Json);
		approved!.PendingBankReview.ShouldBeNull();
		approved.BankDetails!.AccountHolderName.ShouldBe("Updated holder");
		await ShouldFailAsync(await api.PostAsJsonAsync(export, sheetInput), HRErrorCodes.SalaryBankSheetChanged);
		(await AuditCountAsync("revealed", " salary bank sheet.")).ShouldBe(0);
		await SetBankAsync(changed, "3333333333", "=1+1");
		list = await GetAsync(api);
		sheetInput = Sheet(selection);
		using (var response = await api.PostAsJsonAsync(export, sheetInput, Json))
		{
			await EsiPayrollWorkflowScenario.RequireSuccess(response);
			response.Headers.CacheControl!.NoStore.ShouldBeTrue();
			response.Content.Headers.ContentDisposition!.FileName!.Trim('"').ShouldBe($"Salary_bank_sheet_{period}.xlsx");
			var bytes = await response.Content.ReadAsByteArrayAsync();
			if (Environment.GetEnvironmentVariable("SALARY_PAYMENT_ARTIFACTS") is { Length: > 0 } folder)
				await File.WriteAllBytesAsync(Path.Combine(folder, "salary-bank-sheet.xlsx"), bytes);
			using var workbook = new XLWorkbook(new MemoryStream(bytes));
			var sheet = workbook.Worksheet("Bank sheet");
			var rows = sheet.RowsUsed().Skip(1).ToDictionary(x => x.Cell(7).GetString());
			rows.Keys.ShouldBe(["0012345678", "3333333333", "5555555555"], ignoreOrder: true);
			rows["0012345678"].Cell(3).GetString().ShouldBe("Synthetic, Ready");
			rows["3333333333"].Cell(3).HasFormula.ShouldBeFalse();
			rows["3333333333"].Cell(3).GetString().ShouldBe("=1+1");
			rows["0012345678"].Cell(8).GetValue<decimal>().ShouldBe(Row(ready).NetPay);
			workbook.Worksheet("Summary").Cell(6, 2).GetValue<decimal>()
				.ShouldBe(Row(ready).NetPay + Row(changed).NetPay + Row(own).NetPay);
			var checks = workbook.Worksheet("Check before paying").RowsUsed().Skip(1).Select(x => x.Cell(5).GetString()).ToList();
			checks.Count.ShouldBe(4);
			checks.ShouldContain("Bank details are missing.");
			checks.ShouldContain("A payslip correction is pending.");
		}
		(await AuditCountAsync("revealed", " salary bank sheet.")).ShouldBe(3);
		using (var repeat = await api.PostAsJsonAsync(export, sheetInput, Json))
			await EsiPayrollWorkflowScenario.RequireSuccess(repeat);
		(await AuditCountAsync("revealed", " salary bank sheet.")).ShouldBe(6);
		(await GetAsync(api)).ShouldAllBe(x => !x.IsPaid, "Preparing a sheet must not record a payment.");

		record.PaidAt = DateTimeOffset.UtcNow.AddMinutes(10);
		await ShouldFailAsync(await api.PostAsJsonAsync(Root + "/record", record, Json), HRErrorCodes.SalaryPaymentDateInvalid);
		record.PaidAt = DateTimeOffset.UtcNow.AddMinutes(-5);
		(await api.PostAsJsonAsync(Root + "/record", new RecordSalaryPaymentsDto { MonthYear = period, Reference = "x" }, Json))
			.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		string[] expected = [SalaryPaymentOutcomes.Recorded, SalaryPaymentOutcomes.Recorded, SalaryPaymentOutcomes.CorrectionPending,
			SalaryPaymentOutcomes.OwnPayslip, SalaryPaymentOutcomes.NotAvailable];
		(await RecordAsync(record)).ShouldBe(expected);
		(await RecordAsync(record)).ShouldBe(expected); // The same request must be safe to retry.
		(await AuditCountAsync("recorded", " salary payments recorded as paid.")).ShouldBe(1);
		var other = new RecordSalaryPaymentsDto
		{
			MonthYear = period, IdempotencyKey = Guid.NewGuid(), PaidAt = record.PaidAt, Reference = "Another batch",
			DocumentIds = [Row(ready).DocumentId]
		};
		(await RecordAsync(other)).ShouldBe([SalaryPaymentOutcomes.AlreadyPaid]);
		list = await GetAsync(api);
		Row(ready).ShouldSatisfyAllConditions(x => x.IsPaid.ShouldBeTrue(), x => x.PaymentReference.ShouldBe("••••ch 1"), x => x.SheetIssue.ShouldBeNull());
		list.Count(x => x.IsPaid).ShouldBe(2);
		await ShouldFailAsync(await api.PostAsJsonAsync(Root + "/bank-sheet",
			new CreateSalaryBankSheetDto { MonthYear = period, DocumentIds = [Row(ready).DocumentId] }, Json), HRErrorCodes.SalaryBankSheetChanged);

		await VerifyExceptionsAsync(factory, api, period, Row(ready), Row(changed), Row(own), Row(correcting));
		await VerifyUnrecordedTransferAsync(factory, api, period, Row(unknown));

		// Two operators recording the same payslip together: one payment is kept and the other is told.
		var race = await Task.WhenAll(new[] { "First operator", "Second operator" }.Select(reference => RecordAsync(new()
		{
			MonthYear = period, IdempotencyKey = Guid.NewGuid(), PaidAt = record.PaidAt, Reference = reference, DocumentIds = [Row(changed).DocumentId]
		})));
		race.SelectMany(x => x).Order().ShouldBe([SalaryPaymentOutcomes.AlreadyPaid, SalaryPaymentOutcomes.Recorded]);

		await MeasureLargeMonthAsync();

		async Task MeasureLargeMonthAsync()
		{
			await MeasurePageSizesAsync(factory, api, period, Row(correcting).EmployeeId);
			var oversized = await SelectionAsync(api, new { monthYear = period });
			oversized.TotalCount.ShouldBe(1002);
			oversized.Items.ShouldBeEmpty();
			list = (await SelectionAsync(api, new { monthYear = period, search = "COPY" })).Items;
			await VerifyPaymentExportAsync(factory, api, period);
			var batch = list.Where(x => !x.IsPaid && x.SheetIssue is null && !x.IsOwnPayslip).Select(x => x.DocumentId).ToList();
			batch.Count.ShouldBe(1000);
			var sheet = await TimeAsync(async () => await EsiPayrollWorkflowScenario.RequireSuccess(await api.PostAsJsonAsync(Root + "/bank-sheet",
				Sheet(batch), Json)));
			var recorded = await TimeAsync(async () => (await RecordAsync(new()
			{
				MonthYear = period, IdempotencyKey = Guid.NewGuid(), PaidAt = record.PaidAt, Reference = "Large batch", DocumentIds = batch
			})).ShouldAllBe(x => x == SalaryPaymentOutcomes.Recorded));
			output.WriteLine($"1006 payslips: sheet {sheet} ms, record 1000 {recorded} ms");
			(await SelectionAsync(api, new { monthYear = period, documentIds = batch })).Items.ShouldBeEmpty();
		}

		SalaryPaymentRowDto Row(Guid employeeId) => list.Single(x => x.EmployeeId == employeeId);

		CreateSalaryBankSheetDto Sheet(List<Guid> ids) => new()
		{
			MonthYear = period, DocumentIds = ids, ConfirmChangedDetails = true,
			BankRevisions = list.Where(x => ids.Contains(x.DocumentId)).ToDictionary(x => x.DocumentId, x => x.BankRevision!)
		};

		async Task<Guid> CreateStaffAsync(string name, string insuranceNumber)
		{
			var employee = await EmployeeTestHelper.CreateEmployeeAsync(api, name, dateOfJoining: month);
			await workflow.EnrollAsync(employee.Id, insuranceNumber);
			await workflow.SaveCompensationAsync(employee.Id, month, "GROSS", 10000m);
			await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.ActivateAsync(employee.Id));
			await workflow.SeedAttendanceAsync(employee.Id, month);
			return employee.Id;
		}

		Task SetBankAsync(Guid employeeId, string number, string holder) => InTenantAsync(factory, async services =>
		{
			var repository = services.GetRequiredService<IEmployeePayrollDetailsRepository>();
			var details = await repository.GetByEmployeeIdAsync(employeeId);
			var isNew = details is null;
			details ??= new EmployeePayrollDetails(Guid.NewGuid(), employeeId);
			(details.BankName, details.BranchName, details.AccountHolderName, details.AccountNumber, details.IfscCode) =
				("State Bank of India", "Main Branch", holder, number, "SBIN0001234");
			if (isNew) await repository.InsertAsync(details); else await repository.UpdateAsync(details);
		});

		HttpClient Client(string permissions, Guid? tenant = null)
		{
			var client = factory.CreateClient();
			client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, permissions);
			if (tenant is { } id) client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, id.ToString());
			return client;
		}

		async Task<List<SalaryPaymentRowDto>> GetAsync(HttpClient client)
		{
			var response = await client.GetAsync($"{Root}?monthYear={period}");
			await EsiPayrollWorkflowScenario.RequireSuccess(response);
			return (await response.Content.ReadFromJsonAsync<SalaryPaymentMonthDto>(Json))!.Items;
		}

		async Task<List<string>> RecordAsync(RecordSalaryPaymentsDto input)
		{
			var response = await api.PostAsJsonAsync(Root + "/record", input, Json);
			await EsiPayrollWorkflowScenario.RequireSuccess(response);
			return (await response.Content.ReadFromJsonAsync<RecordSalaryPaymentsResultDto>(Json))!.Items.Select(x => x.Outcome).ToList();
		}

		async Task<int> AuditCountAsync(string action, string summary)
		{
			var count = 0;
			await InTenantAsync(factory, async services =>
			{
				var events = await services.GetRequiredService<IRepository<HrAuditEvent, Guid>>().GetListAsync(x => x.Action == action);
				count = events.Count(x => x.Summary.EndsWith(summary, StringComparison.Ordinal));
				events.ShouldAllBe(x => x.ContextJson == null || !x.ContextJson.Contains("NEFT"));
			});
			return count;
		}
	}

	private static async Task ShouldFailAsync(HttpResponseMessage response, string code)
	{
		response.IsSuccessStatusCode.ShouldBeFalse();
		(await response.Content.ReadAsStringAsync()).ShouldContain(code);
	}

	private static async Task<long> TimeAsync(Func<Task> action)
	{
		var watch = Stopwatch.StartNew();
		await action();
		return watch.ElapsedMilliseconds;
	}

	/// <summary>Clones one synthetic payslip inside the disposable database so the month has a school-sized list.</summary>
	private static async Task CopyPayslipAsync(ShikshaMitraDbContext database, Guid employeeId, int start, int end)
	{
		string Table<T>() => $"\"{database.Model.FindEntityType(typeof(T))!.GetTableName()}\"";
		const string staffId = "md5('staff' || n)::uuid", slipId = "md5('slip' || n)::uuid";
		foreach (var (table, filter, values) in new[]
		{
			(Table<Employee>(), "\"Id\"", $"'Id', {staffId}, 'UserId', null, 'EmployeeCode', 'COPY' || n, 'Email', 'copy' || n || '@example.invalid', 'PanLookup', md5('pan' || n), 'AdharLookup', md5('adhar' || n)"),
			(Table<EmployeePayrollDetails>(), "\"EmployeeId\"", $"'Id', md5('bank' || n), 'EmployeeId', {staffId}"),
			(Table<SalarySlip>(), "\"EmployeeId\"", $"'Id', {slipId}, 'EmployeeId', {staffId}"),
			(Table<PayslipDocument>(), "\"EmployeeId\"", $"'Id', md5('document' || n), 'SalarySlipId', {slipId}, 'EmployeeId', {staffId}")
		})
		{
			var sql = $"INSERT INTO {table} SELECT (jsonb_populate_record(source, jsonb_build_object({values}))).* " +
				$"FROM {table} source CROSS JOIN generate_series({start}, {end}) n WHERE source.{filter} = '{employeeId}'";
			await database.Database.ExecuteSqlRawAsync(sql.Replace("{", "{{").Replace("}", "}}"));
		}
	}

	private static async Task InTenantAsync(SalaryPaymentPostgresFactory factory, Func<IServiceProvider, Task> action)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(scope.ServiceProvider);
		await unit.CompleteAsync();
	}
}
