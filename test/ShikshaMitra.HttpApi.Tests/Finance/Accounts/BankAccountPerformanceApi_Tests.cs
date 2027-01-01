using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.BankActivity;
using ShikshaMitra.Finance.Accounts.CashManagement;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Settings.Dtos;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.HttpApi.Controllers.Finance.Accounts.Settings;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Finance.Accounts;

[Collection(BankAccountPerformanceCollection.Name)]
public sealed class BankAccountPerformanceApi_Tests(BankAccountPerformanceApiTestFactory factory, ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<BankAccountPerformanceApiTestFactory>
{
	private const string Route = "/api/bank-accounts";
	private const int Samples = 20;
	private const int TargetMilliseconds = 1000;
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);
	private readonly HashSet<string> covered = new(StringComparer.Ordinal);
	private readonly List<string> failures = [];
	private int nextBankNumber;
	private sealed record Sample(double Elapsed, double App, double Db, double DbOpen, long Commands, bool Success);
	private string YearQuery => $"academicYearId={Factory.SeededAcademicYearId}";

	[BankAccountPerformanceFact]
	public async Task Every_bank_account_route_on_postgres()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		await CashTestDates.EnsureCurrentYearAsync(Client, Factory.SeededAcademicYearId, JsonOptions);
		var date = await CashTestDates.InYearAsync(Factory.Services, Factory.SeededAcademicYearId);
		var smallDocument = Document(10 * 1024);
		var largeDocument = Document(5 * 1024 * 1024);
		var created = new List<BankAccountResponse>();
		output.WriteLine($"PostgreSQL TestServer; synthetic authentication; normal audit; {Samples} steady samples per standard scenario; reads concurrency 4, writes serial.");
		await Measure("POST", Route, "10 KB document", i => Ready(HttpMethod.Post, $"{Route}?{YearQuery}", CreateInput(smallDocument)),
			accept: bytes => { var bank = JsonSerializer.Deserialize<BankAccountResponse>(bytes, JsonOptions)!; bank.Document!.Size.ShouldBe(smallDocument.Content.Length); bank.IsUsedInDownstream.ShouldBeFalse(); created.Add(bank); });
		await Measure("POST", Route, "without document", i => Ready(HttpMethod.Post, $"{Route}?{YearQuery}", CreateInput()),
			accept: bytes => { var bank = JsonSerializer.Deserialize<BankAccountResponse>(bytes, JsonOptions)!; bank.Document.ShouldBeNull(); bank.IsUsedInDownstream.ShouldBeFalse(); created.Add(bank); });
		await Measure("POST", Route, "5 MB document", i => Ready(HttpMethod.Post, $"{Route}?{YearQuery}", CreateInput(largeDocument)), samples: 5,
			accept: bytes => { var bank = JsonSerializer.Deserialize<BankAccountResponse>(bytes, JsonOptions)!; bank.Document!.Size.ShouldBe(largeDocument.Content.Length); created.Add(bank); });
		created.Count.ShouldBe(2 * (Samples + 1) + 6, "Successful fixture creation is required for the remaining routes.");
		var typical = created[0];
		var maximum = created[1];
		var large = created[^1];
		var unused = created[Samples + 1];
		var movement = await SeedMovements(typical, maximum, date);
		var url = $"{Route}?{YearQuery}";
		await Read(Route, "page size 10", _ => url + "&pageSize=10");
		await Read(Route, "search page size 100", _ => url + "&pageSize=100&search=BankPerf");
		await Read(Route, "active only", _ => url + "&includeInactive=false&pageSize=100");
		var filter = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { new { column = "maskedAccountNumber", type = "equals", value = typical.MaskedAccountNumber } }));
		await Read(Route, "masked header filter", _ => url + "&filters=" + filter);
		var page = await GetAndReadAsync<PaginatedBankAccountResponse>(url + "&pageSize=100");
		page.Items.ShouldContain(bank => bank.Id == typical.Id && bank.IsUsedInDownstream && bank.AccountNumber == null);
		page.Items.Single(bank => bank.Id == typical.Id).UsageAreas.ShouldBe(new[] { "Account transactions", "Cash collections" });
		page.Items.Single(bank => bank.Id == maximum.Id).UsageAreas.ShouldBe(new[] { "Account transactions" });
		if (Environment.GetEnvironmentVariable("BANK_ACCOUNT_PERF_LIST_ONLY") == "1")
		{
			output.WriteLine("Focused creation and list verification selected; the full test covers the remaining routes.");
			covered.SetEquals(new[] { "POST " + Route, "GET " + Route }).ShouldBeTrue();
			failures.ShouldBeEmpty();
			return;
		}
		await Read(Route + "/{bankAccountId}", "used bank with document", _ => BankUrl(typical.Id));
		await Read(Route + "/{bankAccountId}", "unused bank without document", _ => BankUrl(unused.Id));
		await Read(Route + "/{bankAccountId:guid}/document", "metadata present", _ => BankUrl(typical.Id) + "/document");
		await Read(Route + "/{bankAccountId:guid}/document", "metadata absent", _ => BankUrl(unused.Id) + "/document");
		await Read(Route + "/{bankAccountId:guid}/document/file", "10 KB", _ => BankUrl(typical.Id) + "/document/file");
		await Read(Route + "/{bankAccountId:guid}/document/file", "5 MB", _ => BankUrl(large.Id) + "/document/file", samples: 5);
		await Read(Route + "/{bankAccountId:guid}/version-impact", "eligible rows", _ => BankUrl(typical.Id) + "/version-impact?bankName=Renamed%20bank");
		await Read(Route + "/{bankAccountId:guid}/version-impact", "no eligible rows", _ => BankUrl(unused.Id) + "/version-impact?bankName=Renamed%20bank");
		var activity = $"{BankUrl(typical.Id)}/activity?{YearQuery}";
		await Read(Route + "/{id:guid}/activity", "populated activities", i => activity + $"&page={1 + i % 4}&pageSize=25");
		await Read(Route + "/{id:guid}/activity", "5,000 movements", i => $"{BankUrl(maximum.Id)}/activity?{YearQuery}&page={1 + i % 4}&pageSize=100");
		await Read(Route + "/{id:guid}/deposits", "populated deposits", _ => $"{BankUrl(typical.Id)}/deposits?{YearQuery}");
		await Read(Route + "/{id:guid}/activity/{movementKey}", "transaction", _ => $"{BankUrl(typical.Id)}/activity/{Uri.EscapeDataString(movement)}?{YearQuery}");
		var deposits = await GetAndReadAsync<BankActivityPage>($"{BankUrl(typical.Id)}/deposits?{YearQuery}");
		deposits.TotalCount.ShouldBe(20);
		var depositKey = Uri.EscapeDataString(deposits.Items[0].Key);
		await Read(Route + "/{id:guid}/activity/{movementKey}", "deposit", _ => $"{BankUrl(typical.Id)}/activity/{depositKey}?{YearQuery}");
		var populated = await GetAndReadAsync<BankActivityPage>(activity);
		populated.TotalCount.ShouldBe(220);
		populated.Summary.Incoming.ShouldBe(22000m);
		populated.BankBalance.ShouldNotBeNull().AvailableBalance.ShouldBe(23000m);
		populated.Categories.Single().Label.ShouldBe("Bank performance income");
		foreach (var format in new[] { "excel", "pdf" })
		{
			await Measure("POST", Route + "/{id:guid}/activity/export", format + " typical", _ => Ready(HttpMethod.Post,
				BankUrl(typical.Id) + "/activity/export", new BankActivityExportRequest { Query = new() { AcademicYearId = Factory.SeededAcademicYearId }, Format = format }));
			await Measure("POST", Route + "/{id:guid}/activity/export", format + " 5,000 movements", _ => Ready(HttpMethod.Post,
				BankUrl(maximum.Id) + "/activity/export", new BankActivityExportRequest { Query = new() { AcademicYearId = Factory.SeededAcademicYearId }, Format = format }), samples: 5);
		}
		await Measure("PUT", Route + "/{bankAccountId}", "ordinary edit", async i =>
		{
			var bank = await GetAndReadAsync<BankAccountResponse>(BankUrl(unused.Id));
			return Request(HttpMethod.Put, BankUrl(bank.Id), EditInput(bank, $"BankPerf edited {i}"));
		});
		await Measure("PUT", Route + "/{bankAccountId}", "replace/remove document", async i =>
		{
			var bank = await GetAndReadAsync<BankAccountResponse>(BankUrl(unused.Id));
			var input = EditInput(bank, bank.BankName);
			if (i % 2 == 0) input.Document = smallDocument; else input.RemoveDocument = true;
			return Request(HttpMethod.Put, BankUrl(bank.Id), input);
		});
		await Measure("PUT", Route + "/{bankAccountId}", "5 MB document replace", async i =>
		{
			var bank = await GetAndReadAsync<BankAccountResponse>(BankUrl(unused.Id));
			var input = EditInput(bank, bank.BankName);
			var replacement = largeDocument.Content.ToArray();
			replacement[^1] = (byte)i;
			input.Document = new() { FileName = largeDocument.FileName, Content = replacement };
			return Request(HttpMethod.Put, BankUrl(bank.Id), input);
		}, samples: 5);
		var downloaded = await Client.GetByteArrayAsync(BankUrl(unused.Id) + "/document/file");
		downloaded.Length.ShouldBe(largeDocument.Content.Length);
		downloaded[^1].ShouldBe((byte)5);
		await Measure("PUT", Route + "/{bankAccountId}", "5 MB document remove", async i =>
		{
			var bank = await GetAndReadAsync<BankAccountResponse>(BankUrl(unused.Id));
			if (bank.Document == null)
			{
				var upload = EditInput(bank, bank.BankName);
				upload.Document = largeDocument;
				using var uploaded = await Client.PutAsJsonAsync(BankUrl(bank.Id), upload, JsonOptions);
				uploaded.EnsureSuccessStatusCode();
				bank = (await uploaded.Content.ReadFromJsonAsync<BankAccountResponse>(JsonOptions))!;
			}
			var input = EditInput(bank, bank.BankName);
			input.RemoveDocument = true;
			return Request(HttpMethod.Put, BankUrl(bank.Id), input);
		}, samples: 5);
		(await GetAndReadAsync<BankAccountResponse>(BankUrl(unused.Id))).Document.ShouldBeNull();
		await Measure("PUT", Route + "/{bankAccountId}", "refresh 200 existing labels", async i =>
		{
			var bank = await GetAndReadAsync<BankAccountResponse>(BankUrl(typical.Id));
			var input = EditInput(bank, $"BankPerf label {i}");
			var impact = await GetAndReadAsync<BankAccountVersionImpactResponse>(BankUrl(bank.Id) + "/version-impact?bankName=" + Uri.EscapeDataString(input.BankName));
			impact.UpdatableUseCount.ShouldBe(200);
			input.UpdateExistingUses = true; input.ExpectedExistingUseCount = impact.UpdatableUseCount;
			input.ExistingUsesToken = impact.ExistingUsesToken; input.ExistingUsesChangeReason = "Synthetic benchmark";
			return Request(HttpMethod.Put, BankUrl(bank.Id), input);
		});
		await Read(Route + "/{bankAccountId:guid}/versions", "history first page", _ => BankUrl(unused.Id) + "/versions?maxResultCount=10");
		await Read(Route + "/{bankAccountId:guid}/versions", "history deep page", _ => BankUrl(unused.Id) + "/versions?skipCount=30&maxResultCount=10");
		await Measure("PUT", Route + "/{bankAccountId:guid}/default", "switch default", async i =>
		{
			var bank = await GetAndReadAsync<BankAccountResponse>(BankUrl(i % 2 == 0 ? typical.Id : maximum.Id));
			return Request(HttpMethod.Put, BankUrl(bank.Id) + "/default", new { bank.ConcurrencyStamp });
		});
		await Measure("PATCH", Route + "/{bankAccountId:guid}/status", "archive/restore", async i =>
		{
			var bank = await GetAndReadAsync<BankAccountResponse>(BankUrl(unused.Id));
			return Request(HttpMethod.Patch, BankUrl(bank.Id) + "/status", new { isActive = !bank.IsActive, deactivationReason = "Synthetic benchmark", bank.ConcurrencyStamp });
		});
		await Measure("DELETE", Route + "/{bankAccountId}", "archived unused", async i =>
		{
			var bank = await PostAndReadAsync<BankAccountResponse>(url, CreateInput());
			using var archived = await Client.PatchAsJsonAsync(BankUrl(bank.Id) + "/status", new { isActive = false, deactivationReason = "Synthetic benchmark", bank.ConcurrencyStamp }, JsonOptions);
			archived.EnsureSuccessStatusCode();
			return Request(HttpMethod.Delete, BankUrl(bank.Id));
		});
		covered.SetEquals(Inventory()).ShouldBeTrue("Every bank-account controller route must be measured.");
		failures.ShouldBeEmpty();
	}

	private static BankAccountDocumentUpload Document(int size)
	{
		var bytes = new byte[size];
		new Random(41).NextBytes(bytes);
		"%PDF-1.7\n"u8.CopyTo(bytes);
		return new() { FileName = "synthetic.pdf", Content = bytes };
	}
	private CreateBankAccountRequest CreateInput(BankAccountDocumentUpload? document = null)
	{
		var number = ++nextBankNumber;
		return new() { BankName = $"BankPerf {number}", BranchName = "Branch", AccountHolderName = "Synthetic school",
			AccountNumber = (100000000000L + number).ToString(CultureInfo.InvariantCulture), IfscCode = "TEST0000123", OpeningBalance = 1000, Document = document };
	}
	private static UpdateBankAccountRequest EditInput(BankAccountResponse bank, string name) => new()
	{
		BankName = name, AccountHolderName = bank.AccountHolderName, BranchName = bank.BranchName,
		AccountNumber = bank.AccountNumber!, IfscCode = bank.IfscCode, AccountType = bank.AccountType,
		OpeningBalance = bank.OpeningBalance, ConcurrencyStamp = bank.ConcurrencyStamp
	};
	private async Task<string> SeedMovements(BankAccountResponse typical, BankAccountResponse maximum, DateTimeOffset date)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var categoryId = Guid.NewGuid();
		await services.GetRequiredService<IRepository<TransactionCategory, Guid>>().InsertAsync(new TransactionCategory(
			categoryId, TenantId, Factory.SeededAcademicYearId, TransactionType.Income, "Bank performance income", null, ["Synthetic"], code: categoryId.ToString("N")));
		var rows = new List<Transaction>();
		foreach (var (bank, count) in new[] { (typical, 200), (maximum, 5000) })
			for (var index = 0; index < count; index++)
			{
				var row = new Transaction(Guid.NewGuid(), TenantId, Factory.SeededAcademicYearId, categoryId,
					$"BankPerf movement {index}", ["Synthetic"], 100, 3, date.UtcDateTime, "Synthetic income", TransactionType.Income);
				row.SetManualRouting("Bank performance income", bank.Id, $"{bank.BankName} • {bank.AccountNumber![^4..]}", null);
				rows.Add(row);
			}
		await services.GetRequiredService<IRepository<Transaction, Guid>>().InsertManyAsync(rows);
		var actor = Guid.Parse(TestAuthHandler.TestUserId);
		var cashRows = new List<CashCollection>();
		for (var i = 0; i < 20; i++)
		{
			var cash = new CashCollection(Guid.NewGuid(), TenantId, Factory.SeededAcademicYearId, Guid.NewGuid(), "synthetic:" + i,
				null, "Cash " + i, "Synthetic payer", 100, date, actor, null, null);
			var deposit = cash.DepositAvailable(actor, typical.Id, typical.BankName, 100, date, null);
			cash.ExtraProperties["DepositBank:" + deposit.Id.ToString("N")] = JsonSerializer.Serialize(new { typical.Id, Label = typical.BankName });
			cashRows.Add(cash);
		}
		await services.GetRequiredService<IRepository<CashCollection, Guid>>().InsertManyAsync(cashRows);
		await unit.CompleteAsync();
		return "transaction:" + rows[0].Id;
	}
	private static string BankUrl(Guid id) => $"{Route}/{id}";
	private static HttpRequestMessage Request(HttpMethod method, string url, object? body = null) => new(method, url)
	{ Content = body == null ? null : JsonContent.Create(body, options: JsonOptions) };
	private static Task<HttpRequestMessage> Ready(HttpMethod method, string url, object? body = null) => Task.FromResult(Request(method, url, body));
	private Task Read(string route, string scenario, Func<int, string> url, int samples = Samples) =>
		Measure("GET", route, scenario, i => Ready(HttpMethod.Get, url(i)), 4, samples);
	private async Task Measure(string method, string route, string scenario, Func<int, Task<HttpRequestMessage>> prepare,
		int concurrency = 1, int samples = Samples, Action<byte[]>? accept = null)
	{
		var key = method + " " + route;
		covered.Add(key);
		var label = key + " (" + scenario + ")";
		async Task<Sample> Send(int i)
		{
			using var request = await prepare(i);
			var start = Stopwatch.GetTimestamp();
			using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseContentRead);
			var body = await response.Content.ReadAsByteArrayAsync();
			var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
			var metrics = new Dictionary<string, double>();
			if (response.Headers.TryGetValues("Server-Timing", out var headers))
				foreach (var header in headers.SelectMany(value => value.Split(',')))
				{
					var parts = header.Trim().Split(";dur=", 2);
					if (parts.Length == 2 && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var ms)) metrics[parts[0]] = ms;
				}
			var count = response.Headers.TryGetValues("X-Test-Db-Command-Count", out var counts) && long.TryParse(counts.FirstOrDefault(), out var value) ? value : -1;
			var success = response.IsSuccessStatusCode && metrics.ContainsKey("app") && metrics.ContainsKey("db") && count >= 0;
			if (success) accept?.Invoke(body);
			else output.WriteLine($"{label}: sample {i}, HTTP {(int)response.StatusCode}, commands captured={count >= 0}");
			return new(elapsed, metrics.GetValueOrDefault("app"), metrics.GetValueOrDefault("db"), metrics.GetValueOrDefault("db-open"), count, success);
		}
		try
		{
			var first = await Send(0);
			var results = new List<Sample>();
			for (var offset = 1; offset <= samples; offset += concurrency)
				results.AddRange(await Task.WhenAll(Enumerable.Range(offset, Math.Min(concurrency, samples - offset + 1)).Select(Send)));
			double P(Func<Sample, double> selector, double quantile) => results.Select(selector).Order().ElementAt((int)Math.Ceiling(samples * quantile) - 1);
			var errors = results.Count(r => !r.Success) + (first.Success ? 0 : 1);
			var p95 = P(r => r.Elapsed, .95);
			output.WriteLine($"{label}: first={first.Elapsed:F1}ms first-db={first.Db:F1}ms first-queries={first.Commands}; n={samples} concurrency={concurrency} errors={errors}; p50={P(r => r.Elapsed, .5):F1}ms p95={p95:F1}ms p99={P(r => r.Elapsed, .99):F1}ms max={results.Max(r => r.Elapsed):F1}ms app-p95={P(r => r.App, .95):F1}ms db-p95={P(r => r.Db, .95):F1}ms db-open-p95={P(r => r.DbOpen, .95):F1}ms queries-p95={P(r => r.Commands, .95):F0}");
			if (errors != 0 || p95 >= TargetMilliseconds) failures.Add($"{label}: errors={errors}, p95={p95:F1}ms");
		}
		catch (Exception exception)
		{
			output.WriteLine($"{label}: scenario failed ({exception.GetType().Name}): {exception.Message}");
			failures.Add(label);
		}
	}
	private static HashSet<string> Inventory() => new[] { typeof(BankAccountController), typeof(BankAccountActivityController) }
		.SelectMany(controller => controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
			.SelectMany(action => action.GetCustomAttributes<HttpMethodAttribute>())
			.SelectMany(attribute => attribute.HttpMethods.Select(method => method + " /" + controller.GetCustomAttribute<RouteAttribute>()!.Template +
				(string.IsNullOrEmpty(attribute.Template) ? "" : "/" + attribute.Template))))
		.ToHashSet(StringComparer.Ordinal);
}
