using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll;

public partial class SalaryPaymentPostgres_Tests
{
	private const string Exceptions = Root + "/exceptions";
	private const string Docs = "/api/payroll/payslip-documents";
	private const string Reconcile = ShikshaMitraSubmodulePermissions.Finance.Accounts_Reconciliation.Add;
	private const string ReadReconciliation = ShikshaMitraSubmodulePermissions.Finance.Accounts_Reconciliation.View;
	private const string Checker = $"{View},{ReadReconciliation},{Reconcile}";

	private static async Task VerifyExceptionsAsync(SalaryPaymentPostgresFactory factory, HttpClient api,
		string month, SalaryPaymentRowDto paid, SalaryPaymentRowDto unpaid, SalaryPaymentRowDto own, SalaryPaymentRowDto correcting)
	{
		using var finance = await IndependentClientAsync(factory, Checker);
		using var reporter = await IndependentClientAsync(factory, $"{Checker},{Issue},{PayrollEdit},{StaffEdit}");
		using var foreign = await IndependentClientAsync(factory, $"{Checker},{Issue}", anotherSchool: true);
		using var unassigned = await IndependentClientAsync(factory, $"{View},{Issue}", assigned: false);
		using var viewer = await IndependentClientAsync(factory, View);
		var alreadyPaid = paid.DocumentId;
		var paidAt = DateTimeOffset.UtcNow.AddMinutes(-2);
		var before = await TotalsAsync(factory);
		var posting = await PostingAsync(factory, paid.EmployeeId);
		var settled = await ReadOverviewAsync(api, month);
		var open = new OpenSalaryPaymentExceptionDto
		{
			DocumentId = alreadyPaid, Kind = "RETURNED", IdempotencyKey = Guid.NewGuid(), Reason = "Returned transfer marker"
		};
		var resolve = new ResolveSalaryPaymentExceptionDto
		{
			DocumentId = alreadyPaid, Resolution = "CONFIRMED", ResolutionNote = "Evidence marker",
			Reference = "External replacement marker", PaidAt = paidAt, IdempotencyKey = Guid.NewGuid()
		};
		paid.CanOpenException.ShouldBeTrue();
		unpaid.CanOpenException.ShouldBeTrue();
		own.CanOpenException.ShouldBeFalse();
		correcting.CanOpenException.ShouldBeFalse();
		(await viewer.PostAsJsonAsync(Exceptions, open)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await finance.PostAsJsonAsync(Exceptions, open)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await api.PostAsJsonAsync(Exceptions, open with { DocumentId = own.DocumentId })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await foreign.GetFromJsonAsync<SalaryPaymentMonthDto>($"{Root}?monthYear={month}"))!.Items.ShouldBeEmpty();
		(await SelectionAsync(foreign, new { monthYear = month, documentIds = new[] { alreadyPaid, unpaid.DocumentId } })).Items.ShouldBeEmpty();
		(await unassigned.GetAsync($"{Root}?monthYear={month}")).IsSuccessStatusCode.ShouldBeFalse();
		(await unassigned.PostAsJsonAsync($"{Root}/selection", new { monthYear = month })).IsSuccessStatusCode.ShouldBeFalse();
		await ConflictAsync(foreign.PostAsJsonAsync(Exceptions, open));
		await ConflictAsync(api.PostAsJsonAsync(Exceptions, open with { DocumentId = correcting.DocumentId, Kind = "UNKNOWN" }));
		await ConflictAsync(api.PostAsJsonAsync(Exceptions, open with { DocumentId = unpaid.DocumentId }));
		var races = await Task.WhenAll(reporter.PostAsJsonAsync(Exceptions, open),
			reporter.PostAsJsonAsync(Exceptions, open with { IdempotencyKey = Guid.NewGuid() }));
		races.Count(x => x.IsSuccessStatusCode).ShouldBe(1);
		await ShouldFailAsync(races.Single(x => !x.IsSuccessStatusCode), HRErrorCodes.SalaryPaymentExceptionConflict);
		var pending = await ReadAsync(races.Single(x => x.IsSuccessStatusCode));
		pending.CanResolve.ShouldBeFalse();
		var paused = await ReadOverviewAsync(api, month);
		var disputed = await PageAsync(api, month, "status=review&filters[0].column=paymentException&filters[0].type=contains&filters[0].value=returned");
		disputed.Items.Single().DocumentId.ShouldBe(alreadyPaid);
		disputed.Summary.ReviewNetPay.ShouldBe(paid.NetPay);
		disputed.Summary.Paid.ShouldBe(1);
		var path = $"{Exceptions}/{pending.Id}/resolve";
		(await RowAsync(finance, alreadyPaid)).PaymentException!.CanResolve.ShouldBeTrue();
		(await RowAsync(viewer, alreadyPaid)).PaymentException!.CanResolve.ShouldBeFalse();
		(await RowAsync(api, alreadyPaid)).CanOpenException.ShouldBeFalse();
		(await viewer.PostAsJsonAsync(path, resolve)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await reporter.PostAsJsonAsync(path, resolve)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await api.PostAsJsonAsync(path, resolve)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		await ConflictAsync(foreign.PostAsJsonAsync(path, resolve));
		await ConflictAsync(finance.PostAsJsonAsync(path, resolve with { Resolution = "UNPAID", PaidAt = null }));
		await ShouldFailAsync(await finance.PostAsJsonAsync(path, resolve with { PaidAt = DateTimeOffset.UtcNow.AddHours(1) }),
			HRErrorCodes.SalaryPaymentDateInvalid);
		var outcomes = await Task.WhenAll(finance.PostAsJsonAsync(path, resolve), finance.PostAsJsonAsync(path, resolve));
		foreach (var result in outcomes) (await ReadAsync(result)).Reference.ShouldBe("••••rker");
		await ConflictAsync(finance.PostAsJsonAsync(path, resolve with { ResolutionNote = "Different evidence" }));
		await ConflictAsync(finance.PostAsJsonAsync(path, resolve with { IdempotencyKey = Guid.NewGuid() }));
		var confirmed = await RowAsync(api, alreadyPaid);
		confirmed.PaymentReference.ShouldBe("••••rker");
		confirmed.PaidAt.ShouldBe(paidAt);
		confirmed.IsPaid.ShouldBeTrue();
		(await TotalsAsync(factory)).ShouldBe(before);
		(await ReadOverviewAsync(api, month)).ShouldBe(settled);

		var wrongReference = await ReadAsync(await reporter.PostAsJsonAsync(Exceptions,
			open with { IdempotencyKey = Guid.NewGuid(), Kind = "INCORRECT", Reason = "Reference transcribed incorrectly" }));
		(await RowAsync(api, alreadyPaid)).PaymentReference.ShouldBe(confirmed.PaymentReference);
		var correctPath = $"{Exceptions}/{wrongReference.Id}/resolve";
		var correction = resolve with
		{
			IdempotencyKey = Guid.NewGuid(), Reference = "Verified-2893", ResolutionNote = "Verified against settlement report"
		};
		(await reporter.PostAsJsonAsync(correctPath, correction)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var corrected = await ReadAsync(await finance.PostAsJsonAsync(correctPath, correction));
		corrected.Kind.ShouldBe("INCORRECT");
		corrected.Reference.ShouldBe("••••2893");
		(await RowAsync(api, alreadyPaid)).PaymentReference.ShouldBe(corrected.Reference);
		var stamp = Uri.EscapeDataString(paidAt.ToString("O"));
		var verified = await PageAsync(api, month, "status=paid&sorting=paidAt%20desc&filters[0].column=paymentReference&filters[0].type=endsWith" +
			$"&filters[0].value=2893&filters[1].column=paidAt&filters[1].type=equals&filters[1].value={stamp}");
		verified.Items.Single().DocumentId.ShouldBe(alreadyPaid);
		(await PostingAsync(factory, paid.EmployeeId)).ShouldBe(posting);
		(await TotalsAsync(factory)).ShouldBe(before);

		var sheet = new CreateSalaryBankSheetDto
		{
			DocumentIds = [unpaid.DocumentId], MonthYear = month, ConfirmChangedDetails = true,
			BankRevisions = new() { [unpaid.DocumentId] = unpaid.BankRevision! }
		};
		await ShouldFailAsync(await reporter.PostAsJsonAsync(Root + "/bank-sheet", sheet), HRErrorCodes.SalaryBankSheetChanged);
		var uncertain = open with { DocumentId = unpaid.DocumentId, IdempotencyKey = Guid.NewGuid(), Kind = "UNKNOWN" };
		var hold = await ReadAsync(await api.PostAsJsonAsync(Exceptions, uncertain));
		(await ReadAsync(await api.PostAsJsonAsync(Exceptions, uncertain))).Id.ShouldBe(hold.Id);
		await ConflictAsync(api.PostAsJsonAsync(Exceptions, uncertain with { Reason = "Changed reason" }));
		var onHold = await RowAsync(api, unpaid.DocumentId);
		onHold.SheetIssue.ShouldBe(SalaryBankSheetIssues.ExceptionPending);
		onHold.BankRevision.ShouldBeNull();
		(await SelectionAsync(api, new { monthYear = month, documentIds = new[] { unpaid.DocumentId } })).Items.ShouldBeEmpty();
		var withheld = await ReadOverviewAsync(api, month);
		var history = await api.GetFromJsonAsync<PayslipDocumentDto[]>($"{Docs}?employeeId={unpaid.EmployeeId}&monthYear={month}");
		history!.Single().PaymentExceptionPending.ShouldBeTrue();
		await ConflictAsync(api.PostAsJsonAsync(Docs + "/payment", new
		{
			unpaid.DocumentId, idempotencyKey = Guid.NewGuid(), paidAt, reference = "Blocked single"
		}));
		await ConflictAsync(api.PostAsJsonAsync("/api/payroll/payslip-corrections", uncertain));
		await ConflictAsync(api.PostAsJsonAsync(Docs + "/replace-facts", uncertain));
		var record = new RecordSalaryPaymentsDto
		{
			DocumentIds = [unpaid.DocumentId], IdempotencyKey = Guid.NewGuid(), MonthYear = month, PaidAt = paidAt, Reference = "Blocked bulk"
		};
		var batch = await api.PostAsJsonAsync(Root + "/record", record);
		(await batch.Content.ReadFromJsonAsync<RecordSalaryPaymentsResultDto>())!.Items.Single().Outcome.ShouldBe(SalaryPaymentOutcomes.ExceptionPending);
		await ShouldFailAsync(await api.PostAsJsonAsync(Root + "/bank-sheet", sheet), HRErrorCodes.SalaryBankSheetChanged);
		var release = resolve with { DocumentId = unpaid.DocumentId, IdempotencyKey = Guid.NewGuid(), Resolution = "UNPAID", PaidAt = null };
		(await ReadAsync(await finance.PostAsJsonAsync($"{Exceptions}/{hold.Id}/resolve", release))).Resolution.ShouldBe("UNPAID");
		(await ReadAsync(await api.PostAsJsonAsync(Exceptions, uncertain))).Id.ShouldBe(hold.Id);
		var released = await RowAsync(api, unpaid.DocumentId);
		released.IsPaid.ShouldBeFalse();
		released.SheetIssue.ShouldBeNull();
		released.BankRevision.ShouldNotBe(unpaid.BankRevision);
		var retry = await api.PostAsJsonAsync(Root + "/record", record);
		await EsiPayrollWorkflowScenario.RequireSuccess(retry);
		var outcome = (await retry.Content.ReadFromJsonAsync<RecordSalaryPaymentsResultDto>())!.Items.Single().Outcome;
		var retriedRow = await RowAsync(api, unpaid.DocumentId);
		settled.ShouldSatisfyAllConditions(
			x => paused.ShouldBe(x with { Paid = x.Paid - 1, UnderReview = x.UnderReview + 1,
				PaidNetPay = x.PaidNetPay - paid.NetPay, UnderReviewNetPay = x.UnderReviewNetPay + paid.NetPay }),
			x => withheld.ShouldBe(x with { Issued = x.Issued - 1, UnderReview = x.UnderReview + 1,
				UnderReviewNetPay = x.UnderReviewNetPay + unpaid.NetPay }),
			_ => outcome.ShouldBe(SalaryPaymentOutcomes.ExceptionPending, "A retry cannot pay a skipped row after release."),
			_ => retriedRow.IsPaid.ShouldBeFalse());
		record.Reference = "Changed command";
		await ConflictAsync(api.PostAsJsonAsync(Root + "/record", record));
		(await ReadOverviewAsync(api, month)).ShouldBe(settled);
		await ShouldFailAsync(await api.PostAsJsonAsync(Root + "/bank-sheet", sheet), HRErrorCodes.SalaryBankSheetChanged);
		(await TotalsAsync(factory)).ShouldBe(before);
		await InTenantAsync(factory, async services =>
		{
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var original = await db.Set<SalarySlip>().SingleAsync(x => x.EmployeeId == paid.EmployeeId);
			var receipt = await db.Set<PayrollCommandReceipt>().SingleAsync(x => x.Key == record.IdempotencyKey);
			receipt.ResultJson.ShouldContain(SalaryPaymentOutcomes.ExceptionPending);
			receipt.ResultJson.ShouldNotContain(unpaid.EmployeeName);
			receipt.ResultJson.ShouldNotContain("Blocked bulk");
			receipt.BindingJson!.ShouldNotContain("Blocked bulk");
			original.PaymentReference.ShouldBe("NEFT batch 1");
			original.PaidAt.ShouldBe(paid.PaidAt);
			original.ExtraProperties.Values.ShouldAllBe(x => x == null || !x.ToString()!.Contains("marker"));
			var events = await db.Set<HrAuditEvent>().Where(x => x.EntityType == "salary_payment_exception").ToListAsync();
			events.Count.ShouldBe(6);
			events.ShouldAllBe(x => x.ContextJson == null || !x.ContextJson.Contains("marker"));
		});

		async Task<SalaryPaymentRowDto> RowAsync(HttpClient client, Guid id) =>
			(await client.GetFromJsonAsync<SalaryPaymentMonthDto>($"{Root}?monthYear={month}"))!.Items.Single(x => x.DocumentId == id);

		static async Task ConflictAsync(Task<HttpResponseMessage> response) =>
			await ShouldFailAsync(await response, HRErrorCodes.SalaryPaymentExceptionConflict);

		static async Task<SalaryPaymentExceptionDto> ReadAsync(HttpResponseMessage response)
		{
			await EsiPayrollWorkflowScenario.RequireSuccess(response);
			return (await response.Content.ReadFromJsonAsync<SalaryPaymentExceptionDto>())!;
		}
	}

	private sealed record PaymentTotals(int Paid, int Issued, int UnderReview, decimal PaidNetPay,
		decimal IssuedNetPay, decimal UnderReviewNetPay);

	private static async Task<PaymentTotals> ReadOverviewAsync(HttpClient api, string month)
	{
		var data = await api.GetFromJsonAsync<JsonElement>($"/api/payroll/run/overview?month={month}");
		var cycle = data.GetProperty("cycle");
		var amounts = data.GetProperty("amounts");
		return new(cycle.GetProperty("paid").GetInt32(), cycle.GetProperty("issued").GetInt32(),
			cycle.GetProperty("underReview").GetInt32(), amounts.GetProperty("paidNetPay").GetDecimal(),
			amounts.GetProperty("issuedNetPay").GetDecimal(), amounts.GetProperty("underReviewNetPay").GetDecimal());
	}

	private static async Task VerifyUnrecordedTransferAsync(SalaryPaymentPostgresFactory factory, HttpClient api, string period,
		SalaryPaymentRowDto row)
	{
		using var finance = await IndependentClientAsync(factory, Checker);
		var open = new OpenSalaryPaymentExceptionDto
		{
			DocumentId = row.DocumentId, IdempotencyKey = Guid.NewGuid(), Kind = "UNKNOWN", Reason = "Awaiting result"
		};
		var response = await api.PostAsJsonAsync(Exceptions, open);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		var hold = (await response.Content.ReadFromJsonAsync<SalaryPaymentExceptionDto>())!;
		var before = await TotalsAsync(factory);
		var resolution = new ResolveSalaryPaymentExceptionDto
		{
			DocumentId = row.DocumentId, IdempotencyKey = Guid.NewGuid(), Resolution = "CONFIRMED",
			ResolutionNote = "External settlement checked", Reference = "TEST-1389", PaidAt = DateTimeOffset.UtcNow.AddMinutes(-1)
		};
		for (var attempt = 0; attempt < 2; attempt++)
			await EsiPayrollWorkflowScenario.RequireSuccess(await finance.PostAsJsonAsync($"{Exceptions}/{hold.Id}/resolve", resolution));
		var rows = await api.GetFromJsonAsync<SalaryPaymentMonthDto>($"{Root}?monthYear={period}");
		var reconciled = rows!.Items.Single(x => x.DocumentId == row.DocumentId);
		reconciled.IsPaid.ShouldBeTrue();
		reconciled.PaymentReference.ShouldBe("••••1389");
		(await TotalsAsync(factory)).ShouldBe((before.Documents, before.Expenses, before.Payments + 1));
	}

	private static async Task<(Guid Expense, Guid Bank, decimal Amount)> PostingAsync(SalaryPaymentPostgresFactory factory, Guid employee)
	{
		(Guid, Guid, decimal) result = default;
		await InTenantAsync(factory, async services =>
		{
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var slip = await db.Set<SalarySlip>().SingleAsync(x => x.EmployeeId == employee);
			slip.PayrollExpenseId.ShouldNotBeNull();
			var source = $"payroll:{slip.PayrollExpenseId:N}";
			var entry = await db.Set<Transaction>().SingleAsync(x => x.SourceKey == source);
			entry.BankAccountId.ShouldBe(slip.PayrollBankAccountId);
			entry.Amount.ShouldBe(slip.NetSalary);
			result = (entry.Id, entry.BankAccountId!.Value, entry.Amount);
		});
		return result;
	}

	private static async Task<(int Documents, int Expenses, int Payments)> TotalsAsync(SalaryPaymentPostgresFactory factory)
	{
		(int, int, int) totals = default;
		await InTenantAsync(factory, async services =>
		{
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			totals = (await db.Set<PayslipDocument>().CountAsync(), await db.Set<Transaction>().CountAsync(),
				await db.Set<SalarySlip>().CountAsync(x => x.Status == SalarySlipStatus.Paid));
		});
		return totals;
	}

	private static async Task<HttpClient> IndependentClientAsync(SalaryPaymentPostgresFactory factory,
		string permissions, bool anotherSchool = false, bool assigned = true)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var user = Guid.NewGuid();
		if (anotherSchool)
		{
			using var host = services.GetRequiredService<ICurrentTenant>().Change(null);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var tenant = await services.GetRequiredService<TenantManager>().CreateAsync($"Settlement-{user:N}");
			await services.GetRequiredService<ITenantRepository>().InsertAsync(tenant, autoSave: true);
			school = tenant.Id;
			await unit.CompleteAsync();
		}
		using var current = services.GetRequiredService<ICurrentTenant>().Change(school);
		using var setup = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		db.Add(new IdentityUser(user, $"reviewer{user:N}", $"{user:N}@example.invalid", school));
		if (assigned) db.Add(new UserScopeAssignment(Guid.NewGuid(), school, userId: user));
		await setup.CompleteAsync();
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, school.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, user.ToString());
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, permissions);
		return client;
	}
}
