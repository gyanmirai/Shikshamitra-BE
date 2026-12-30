using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Controllers.Finance.Policies;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Finance.Fees.Settings;

[Collection(RefundPolicyPerformanceCollection.Name)]
public sealed class RefundPolicyPerformanceApi_Tests(
	RefundPolicyPerformanceApiTestFactory factory, ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<RefundPolicyPerformanceApiTestFactory>
{
	private const int Samples = 20;
	private const int ReadConcurrency = 4;
	private const int TargetMilliseconds = 1000;
	private const string Policies = "/api/finance/refund-policies";
	private const string Detail = Policies + "/{id:guid}";
	private readonly HashSet<string> covered = new(StringComparer.Ordinal);
	private readonly List<string> failures = [];
	private sealed record Sample(double Elapsed, double App, double Db, double DbOpen, long QueryCount, bool Success);
	private sealed record Dataset(RefundPolicy[] Rows, Guid[] HeadIds, Guid ExpenseId);

	[RefundPolicyPerformanceFact]
	public async Task Every_refund_policy_route_meets_the_local_PostgreSQL_p95_target()
	{
		var data = await SeedAsync();
		var year = Factory.SeededAcademicYearId;
		string Url(int i) => $"{Policies}/{data.Rows[i + 1].Id}";
		output.WriteLine($"PostgreSQL TestServer, synthetic authentication, host initialization and academic seed={factory.ColdHostMilliseconds:F1}ms");
		output.WriteLine("40 active policies, 30 saved versions each, 48 fee heads, 42 fee structures, 500 assigned students. Reads: 4 concurrent; writes: sequential; 20 warm samples and one first sample per scenario.");
		var emptyYear = Guid.NewGuid();
		await Measure(HttpMethod.Get, Policies, _ => Request(HttpMethod.Get,
			$"{Policies}?academicYearId={emptyYear}&includeArchived=true&skipCount=0&maxResultCount=10"),
			ReadConcurrency, "empty first page");
		await Measure(HttpMethod.Get, Policies, _ => Request(HttpMethod.Get, $"{Policies}?academicYearId={year}&maxResultCount=20"), ReadConcurrency);
		await Measure(HttpMethod.Get, Policies, _ => Request(HttpMethod.Get, $"{Policies}?academicYearId={year}&maxResultCount=20&sorting=feeHeadScope%20desc&allowedPayoutMethod=Cash"), ReadConcurrency, "filtered sorted page");
		await Measure(HttpMethod.Get, Detail, i => Request(HttpMethod.Get, Url(i)), ReadConcurrency);
		await Measure(HttpMethod.Get, Detail + "/impact", i => Request(HttpMethod.Get, Url(i) + "/impact"), ReadConcurrency);
		await Measure(HttpMethod.Get, Detail + "/version-impact", i => Request(HttpMethod.Get, Url(i) + "/version-impact"), ReadConcurrency);
		await Measure(HttpMethod.Get, Detail + "/versions", i => Request(HttpMethod.Get, Url(i) + "/versions?maxResultCount=20"), ReadConcurrency);
		await Measure(HttpMethod.Post, Detail + "/simulate", i => Request(HttpMethod.Post, Url(i) + "/simulate", new RefundPolicySimulateRequestDto { SettledPaidAmount = 1000, RequestedAmount = 300 }), ReadConcurrency);
		CreateUpdateRefundPolicyDto Input(string name, string? stamp = null) => new()
		{
			AcademicYearId = year, PolicyName = name, Status = "Active", ConcurrencyStamp = stamp,
			ChangeReason = "Benchmark edit", FeeHeadScope = "SelectedFeeHeads", ApplicableFeeHeadIds = [.. data.HeadIds],
			ExpenseCategoryId = data.ExpenseId, AllowedPayoutMethods = ["Cash"], AmountMode = "Percentage", PercentageValue = 75m
		};
		await Measure(HttpMethod.Post, Policies, i => Request(HttpMethod.Post, Policies, Input($"New benchmark {i:D2}")));
		await MeasurePrepared(HttpMethod.Put, Detail, async i =>
		{
			var current = await GetAndReadAsync<RefundPolicyDto>(Url(i));
			return Request(HttpMethod.Put, Url(i), Input(current.PolicyName, current.ConcurrencyStamp));
		});
		await Measure(HttpMethod.Post, Detail + "/clone", i => Request(HttpMethod.Post, Url(i) + "/clone", new RefundPolicyCloneRequestDto()));
		await Measure(HttpMethod.Delete, Detail, i => Request(HttpMethod.Delete, Url(i)));
		await Measure(HttpMethod.Post, Detail + "/unarchive", i => Request(HttpMethod.Post, Url(i) + "/unarchive"));
		await AssertLifecycleAndPermissionsAsync(data);

		var inventory = typeof(RefundPoliciesController).GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public)
			.SelectMany(action => action.GetCustomAttributes<HttpMethodAttribute>())
			.SelectMany(attribute => attribute.HttpMethods.Select(method => method + " " + Policies + (string.IsNullOrEmpty(attribute.Template) ? "" : "/" + attribute.Template)))
			.ToHashSet(StringComparer.Ordinal);
		covered.SetEquals(inventory).ShouldBeTrue("Every controller route must have a measured scenario.");
		failures.ShouldBeEmpty(string.Join(Environment.NewLine, failures));
	}

	private async Task AssertLifecycleAndPermissionsAsync(Dataset data)
	{
		var activeId = data.Rows[22].Id;
		var detail = await GetAndReadAsync<RefundPolicyDto>($"{Policies}/{activeId}");
		var activeVersions = await GetAndReadAsync<PagedResultDto<FinancePolicyVersionDto>>($"{Policies}/{activeId}/versions?maxResultCount=1");
		detail.CurrentVersionId.ShouldBe(activeVersions.Items.Single().Id);
		detail.FeeHeadNames.Count.ShouldBe(data.HeadIds.Length);
		detail.ExpenseCategoryName.ShouldBe("Benchmark expense");
		detail.IsAttachable.ShouldBeTrue();
		var activeList = await GetAndReadAsync<PagedResultDto<RefundPolicyDto>>(
			$"{Policies}?academicYearId={detail.AcademicYearId}&search={Uri.EscapeDataString(detail.PolicyName)}&includeArchived=true&maxResultCount=10");
		activeList.Items.Single().CurrentVersionId.ShouldBe(detail.CurrentVersionId);
		activeList.Items.Single().IsUsedInDownstream.ShouldBeFalse();
		var pastEnd = await GetAndReadAsync<PagedResultDto<RefundPolicyDto>>(
			$"{Policies}?academicYearId={detail.AcademicYearId}&search={Uri.EscapeDataString(detail.PolicyName)}&includeArchived=true&skipCount=10&maxResultCount=10");
		pastEnd.TotalCount.ShouldBe(1);
		pastEnd.Items.ShouldBeEmpty();

		var editedId = data.Rows[1].Id;
		var draft = await GetAndReadAsync<RefundPolicyDto>($"{Policies}/{editedId}");
		var history = await GetAndReadAsync<PagedResultDto<FinancePolicyVersionDto>>($"{Policies}/{editedId}/versions?maxResultCount=3");
		draft.Status.ShouldBe("Draft");
		draft.CurrentVersionId.ShouldBeNull();
		draft.IsUsedInDownstream.ShouldBeTrue();
		var draftList = await GetAndReadAsync<PagedResultDto<RefundPolicyDto>>(
			$"{Policies}?academicYearId={draft.AcademicYearId}&policyNameFilter={Uri.EscapeDataString(draft.PolicyName)}&policyNameOperator=equals&maxResultCount=10");
		draftList.Items.Single().CurrentVersionId.ShouldBeNull();
		draftList.Items.Single().IsUsedInDownstream.ShouldBeTrue();
		history.TotalCount.ShouldBe(33);
		history.Items.Select(x => x.ChangeAction).ShouldBe(new[] { "unarchived", "archived", "edited" });
		var impact = await GetAndReadAsync<RefundPolicyImpactDto>($"{Policies}/{editedId}/impact");
		impact.AttachedFeeStructureCount.ShouldBe(2);
		impact.StudentAssignmentCount.ShouldBe(24);
		var versionImpact = await GetAndReadAsync<FinancePolicyVersionImpactDto>($"{Policies}/{editedId}/version-impact");
		versionImpact.DraftFeeStructureCount.ShouldBe(1);
		versionImpact.ProtectedDraftCount.ShouldBe(1);

		using var viewer = Factory.CreateClient();
		viewer.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "accountant");
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.View);
		using var permitted = await viewer.GetAsync($"{Policies}/{activeId}");
		permitted.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var denied = await viewer.DeleteAsync($"{Policies}/{activeId}");
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var deniedEdit = await viewer.PostAsJsonAsync($"{Policies}/{activeId}/clone", new RefundPolicyCloneRequestDto(), JsonOptions);
		deniedEdit.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var foreign = Factory.CreateClient();
		foreign.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, Guid.NewGuid().ToString());
		using var isolated = await foreign.GetAsync($"{Policies}/{activeId}");
		isolated.IsSuccessStatusCode.ShouldBeFalse();
	}

	private async Task<Dataset> SeedAsync()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var year = Factory.SeededAcademicYearId;
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var income = new TransactionCategory(Guid.NewGuid(), tenantId, year, TransactionType.Income, "Benchmark income", null);
		var expense = new TransactionCategory(Guid.NewGuid(), tenantId, year, TransactionType.Expense, "Benchmark expense", null);
		var category = new FeeCategory(Guid.NewGuid(), tenantId, year, "Benchmark fees", null);
		var heads = Enumerable.Range(0, 48).Select(i => new FeeHead(Guid.NewGuid(), tenantId, year, category.Id, $"Benchmark head {i:D2}", null, false, null, income.Id)).ToArray();
		await services.GetRequiredService<IRepository<TransactionCategory, Guid>>().InsertManyAsync([income, expense]);
		await services.GetRequiredService<IRepository<FeeCategory, Guid>>().InsertAsync(category);
		await services.GetRequiredService<IRepository<FeeHead, Guid>>().InsertManyAsync(heads);
		var policies = new List<RefundPolicy>();
		var versions = new List<FinancePolicyVersion>();
		var pins = new List<Guid>();
		for (var i = 0; i < 40; i++)
		{
			var model = new RefundPolicyUpdateModel($"Benchmark policy {i:D2}", $"BENCH-{i:D2}", "Synthetic history", RefundPolicyStatus.Active, i == 0,
				RefundFeeHeadScope.SelectedFeeHeads, heads.Select(x => x.Id).ToArray(), false, false, true,
				RefundAmountMode.Percentage, 75m, null, null, null, RoundingMethodType.RoundUp, RefundDeductionType.None,
				null, null, null, [RefundPayoutMethod.Cash], null, expense.Id);
			var policy = new RefundPolicy(Guid.NewGuid(), tenantId, year, model);
			for (var v = 1; v <= 30; v++)
			{
				if (v > 1) policy.Update(model);
				var snapshot = policy.ToSnapshot() with { FeeHeadNames = heads.ToDictionary(x => x.Id, x => x.Name), ExpenseCategoryName = expense.Name };
				versions.Add(new FinancePolicyVersion(Guid.NewGuid(), tenantId, "refund", policy.Id, year, policy.Version,
					policy.PolicyName, policy.Status.ToString(), JsonSerializer.Serialize(snapshot), v == 1 ? "created" : "edited", "Benchmark history"));
			}
			policies.Add(policy);
			pins.Add(versions[^1].Id);
		}
		await services.GetRequiredService<IRepository<RefundPolicy, Guid>>().InsertManyAsync(policies);
		await services.GetRequiredService<IRepository<FinancePolicyVersion, Guid>>().InsertManyAsync(versions);
		var book = new ReceiptBook(Guid.NewGuid(), tenantId, year, Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId,
			"Benchmark book", "RBP", "", 1, 99999, "Synthetic benchmark");
		await services.GetRequiredService<IRepository<ReceiptBook, Guid>>().InsertAsync(book);
		var metadata = new FeeStructureMetadata(Guid.NewGuid(), tenantId, year, Factory.SeededBoardId, Factory.SeededMediumId, book.Id, "Benchmark metadata");
		await services.GetRequiredService<IRepository<FeeStructureMetadata, Guid>>().InsertAsync(metadata);
		var structures = Enumerable.Range(0, 42).Select(i =>
		{
			var structure = new FeeStructure(Guid.NewGuid(), tenantId, metadata.Id, Factory.SeededStandardId, $"Benchmark structure {i:D2}");
			structure.AttachRefundPolicy(policies[i % 21 + 1].Id, pins[i % 21 + 1]);
			return structure;
		}).ToArray();
		await services.GetRequiredService<IRepository<FeeStructure, Guid>>().InsertManyAsync(structures);
		var students = new List<Student>();
		var assignments = new List<StudentFeeStructure>();
		for (var i = 0; i < 500; i++)
		{
			var student = new Student(Guid.NewGuid(), tenantId, $"BenchmarkStudent{i:D4}", null, "Synthetic", year,
				Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId, Factory.SeededStandardId, Factory.SeededDivisionId,
				status: StudentLifeCycleStatusEnum.Enrolled);
			students.Add(student);
			var index = i % 21;
			assignments.Add(new StudentFeeStructure(Guid.NewGuid(), tenantId, student.Id, structures[index].Id, year,
				null, null, ConcessionFeeHeadScope.EntireFeeStructure, [], refundPolicyId: policies[index + 1].Id, refundPolicyVersionId: pins[index + 1]));
		}
		await services.GetRequiredService<IRepository<Student, Guid>>().InsertManyAsync(students);
		await services.GetRequiredService<IRepository<StudentFeeStructure, Guid>>().InsertManyAsync(assignments);
		await uow.CompleteAsync();
		return new(policies.ToArray(), heads.Select(x => x.Id).ToArray(), expense.Id);
	}

	private static HttpRequestMessage Request(HttpMethod method, string url, object? body = null) =>
		new(method, url) { Content = body == null ? null : JsonContent.Create(body, options: JsonOptions) };

	private Task Measure(HttpMethod method, string route, Func<int, HttpRequestMessage> build,
		int concurrency = 1, string? scenario = null, Func<HttpStatusCode, string, bool>? expected = null) =>
		MeasurePrepared(method, route, i => Task.FromResult(build(i)), concurrency, scenario, expected);

	private async Task MeasurePrepared(HttpMethod method, string route, Func<int, Task<HttpRequestMessage>> build,
		int concurrency = 1, string? scenario = null, Func<HttpStatusCode, string, bool>? expected = null)
	{
		var key = $"{method.Method} {route}";
		covered.Add(key);
		var label = scenario == null ? key : $"{key} ({scenario})";
		expected ??= (status, _) => (int)status is >= 200 and < 300;

		async Task<Sample> Send(int index)
		{
			// Prepare concurrency stamps and other preconditions outside the measurement.
			using var request = await build(index);
			var started = Stopwatch.GetTimestamp();
			using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseContentRead);
			var content = await response.Content.ReadAsStringAsync();
			var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
			var timings = new Dictionary<string, double>(StringComparer.Ordinal);
			if (response.Headers.TryGetValues("Server-Timing", out var headers))
				foreach (var header in headers.SelectMany(value => value.Split(',')))
				{
					var parts = header.Trim().Split(";dur=", 2, StringSplitOptions.None);
					if (parts.Length == 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
						timings[parts[0]] = ms;
				}

			var count = response.Headers.TryGetValues("X-Test-Db-Command-Count", out var counts) &&
				long.TryParse(counts.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var commands)
					? commands : -1;
			var valid = expected(response.StatusCode, content) && timings.ContainsKey("app") &&
				timings.ContainsKey("db") && timings.ContainsKey("db-open") && count >= 0;
			if (!valid)
				output.WriteLine($"{label}: sample {index}, HTTP {(int)response.StatusCode}, metrics available={count >= 0}");
			return new(elapsed, timings.GetValueOrDefault("app"), timings.GetValueOrDefault("db"),
				timings.GetValueOrDefault("db-open"), count, valid);
		}

		try
		{
			var first = await Send(0);
			var samples = new Sample[Samples];
			for (var offset = 0; offset < Samples; offset += concurrency)
			{
				var batch = await Task.WhenAll(Enumerable.Range(offset + 1, Math.Min(concurrency, Samples - offset)).Select(Send));
				batch.CopyTo(samples, offset);
			}
			var errors = samples.Count(sample => !sample.Success) + (first.Success ? 0 : 1);
			double P(Func<Sample, double> getter, double percentile)
			{
				var sorted = samples.Select(getter).Order().ToArray();
				return sorted[(int)Math.Ceiling(sorted.Length * percentile) - 1];
			}
			var p95 = P(s => s.Elapsed, .95);
			output.WriteLine($"{label}: first={first.Elapsed:F1}ms first-db={first.Db:F1}ms first-queries={first.QueryCount}; n={Samples} concurrency={concurrency} errors={errors}; " +
				$"p50={P(s => s.Elapsed, .50):F1}ms p95={p95:F1}ms p99={P(s => s.Elapsed, .99):F1}ms app-p95={P(s => s.App, .95):F1}ms " +
				$"db-p95={P(s => s.Db, .95):F1}ms db-open-p95={P(s => s.DbOpen, .95):F1}ms queries-p95={P(s => s.QueryCount, .95):F0}");
			if (errors != 0 || p95 >= TargetMilliseconds)
				failures.Add($"{label}: errors={errors}, p95={p95:F1}ms");
		}
		catch (Exception error)
		{
			// Retain later independent routes, and fail the final test. Avoid logging response
			// content, authentication information or connection strings.
			failures.Add($"{label}: {error.GetType().Name}");
			output.WriteLine($"{label}: scenario failed ({error.GetType().Name})");
		}
	}
}
