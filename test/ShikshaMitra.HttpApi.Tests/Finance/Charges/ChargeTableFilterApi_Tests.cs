using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Shouldly;
using ShikshaMitra.Finance.Fees.Charges.Dtos;
using ShikshaMitra.Finance.Accounts;
using ShikshaMitra.Infrastructure.Traits;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Finance.Charges;

[Collection(FinanceRoutingApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Finance)]
public class ChargeTableFilterApi_Tests(FinanceRoutingApiTestFactory factory, ITestOutputHelper output) : ChargeApiTestsBase(factory)
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Category_and_due_dates_filter_rows_and_every_tab_before_paging()
	{
		var (studentId, boardId) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var categoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: true);
		var otherCategoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: false);
		var prefix = $"Charge-range-{Guid.NewGuid():N}";
		var start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3), TimeSpan.Zero);
		var end = start.AddDays(2);

		async Task CreateAsync(Guid category, DateTimeOffset due, string suffix)
		{
			var input = ChargeTestHelper.BuildCreateDto(studentId, category);
			input.ChargeName = $"{prefix}-{suffix}";
			input.DueDate = due;
			var created = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
			created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
		}

		await CreateAsync(categoryId, start.AddMinutes(-1), "before");
		await CreateAsync(categoryId, start, "first");
		await CreateAsync(categoryId, end.AddMinutes(-1), "last");
		await CreateAsync(categoryId, end, "after");
		await CreateAsync(otherCategoryId, start, "other");

		var categories = await Client.GetFromJsonAsync<List<ChargeCategoryOption>>(
			$"{BaseUrl}/category-options?academicYearId={Factory.SeededAcademicYearId}", JsonOptions);
		categories.ShouldNotBeNull();
		categories.Select(category => category.Id).ShouldContain(categoryId);
		categories.Select(category => category.Id).ShouldContain(otherCategoryId);

		var url = $"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}&search={prefix}" +
			$"&boardId={boardId}&educationMediumId={Factory.SeededMediumId}" +
			$"&standardId={Factory.SeededStandardId}&divisionId={Factory.SeededDivisionId}" +
			$"&chargeCategoryId={categoryId}&dueDateFrom={Uri.EscapeDataString(start.ToString("O"))}" +
			$"&dueDateBefore={Uri.EscapeDataString(end.ToString("O"))}";
		var first = await Client.GetFromJsonAsync<ChargeListResponse>($"{url}&pageSize=1&sortBy=dueDate", JsonOptions);
		first.ShouldNotBeNull();
		first.TotalCount.ShouldBe(2);
		first.PendingCount.ShouldBe(2);
		first.InProcessCount.ShouldBe(0);
		first.CompletedCount.ShouldBe(0);
		first.RejectedCount.ShouldBe(0);
		first.Items.Single().ChargeName.ShouldBe($"{prefix}-first");
		var second = await Client.GetFromJsonAsync<ChargeListResponse>($"{url}&pageSize=1&page=2&sortBy=dueDate", JsonOptions);
		second.ShouldNotBeNull();
		second.Items.Single().ChargeName.ShouldBe($"{prefix}-last");
		var inProcess = await Client.GetFromJsonAsync<ChargeListResponse>($"{url}&status=1", JsonOptions);
		inProcess.ShouldNotBeNull();
		inProcess.Items.ShouldBeEmpty();
		inProcess.PendingCount.ShouldBe(2);

		var invalid = await Client.GetAsync($"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}" +
			$"&dueDateFrom={Uri.EscapeDataString(end.ToString("O"))}&dueDateBefore={Uri.EscapeDataString(start.ToString("O"))}");
		invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task List_query_count_does_not_grow_per_displayed_charge()
	{
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var categoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: true);
		var prefix = $"Charge-list-query-{Guid.NewGuid():N}";
		for (var index = 0; index < 3; index++)
		{
			var input = ChargeTestHelper.BuildCreateDto(studentId, categoryId);
			input.ChargeName = $"{prefix}-{index}";
			var created = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
			created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
		}

		var url = $"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}&status=0&search={prefix}";
		var routingFactory = (FinanceRoutingApiTestFactory)Factory;
		var beforeSingle = routingFactory.ReadCommandCount;
		var single = await Client.GetFromJsonAsync<ChargeListResponse>($"{url}-0", JsonOptions);
		var singleCount = routingFactory.ReadCommandCount - beforeSingle;
		single.ShouldNotBeNull();
		single.TotalCount.ShouldBe(1);
		singleCount.ShouldBeGreaterThan(0);

		var beforeAll = routingFactory.ReadCommandCount;
		var all = await Client.GetFromJsonAsync<ChargeListResponse>(url, JsonOptions);
		var allCount = routingFactory.ReadCommandCount - beforeAll;
		all.ShouldNotBeNull();
		all.TotalCount.ShouldBe(3);
		all.Items.Count.ShouldBe(3);
		allCount.ShouldBeGreaterThan(0);
		(allCount - singleCount).ShouldBeLessThanOrEqualTo(4);

		var beforeEmptyPage = routingFactory.ReadCommandCount;
		var emptyPage = await Client.GetFromJsonAsync<ChargeListResponse>($"{url}&pageSize=1&page=4", JsonOptions);
		var emptyPageCount = routingFactory.ReadCommandCount - beforeEmptyPage;
		emptyPage.ShouldNotBeNull();
		emptyPage.Items.ShouldBeEmpty();
		emptyPage.TotalCount.ShouldBe(3);
		emptyPage.PendingCount.ShouldBe(all.PendingCount);
		emptyPageCount.ShouldBeLessThan(allCount);
		output.WriteLine($"Read commands: single={singleCount}, all={allCount}, empty page={emptyPageCount}.");

		if (Environment.GetEnvironmentVariable("CHARGE_PERF") == "1")
		{
			const int samples = 20;
			var elapsed = new List<double>(samples);
			for (var sample = 0; sample < samples; sample++)
			{
				var stopwatch = Stopwatch.StartNew();
				var response = await Client.GetFromJsonAsync<ChargeListResponse>($"{url}&pageSize=1&page={sample % 3 + 1}", JsonOptions);
				stopwatch.Stop();
				response.ShouldNotBeNull();
				response.Items.Count.ShouldBe(1);
				elapsed.Add(stopwatch.Elapsed.TotalMilliseconds);
			}
			elapsed.Sort();
			double Percentile(double percentile) => elapsed[(int)Math.Ceiling(samples * percentile) - 1];
			output.WriteLine($"Charge list local diagnostic: {samples} sequential successful HTTP requests; " +
				$"p50={Percentile(0.50):F1} ms, p95={Percentile(0.95):F1} ms, p99={Percentile(0.99):F1} ms.");
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Amount_Header_Filter_Is_Applied_Before_Counting_And_Paging()
	{
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var categoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: true);
		var search = $"Filter-{Guid.NewGuid():N}";
		foreach (var amount in new[] { 50m, 150m })
		{
			var input = ChargeTestHelper.BuildCreateDto(studentId, categoryId);
			input.ChargeName = search;
			input.Amount = amount;
			var created = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
			created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
		}
		var filters = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { new { column = "amount", type = "greaterThan", value = 100 } }));
		var url = $"{BaseUrl}?academicYearId={Factory.SeededAcademicYearId}&status=0&search={search}&pageSize=1";
		var filtered = await Client.GetFromJsonAsync<ChargeListResponse>($"{url}&filters={filters}", JsonOptions);
		filtered.ShouldNotBeNull();
		filtered.TotalCount.ShouldBe(1);
		filtered.Items.Single().Amount.ShouldBe(150m);
		var next = await Client.GetFromJsonAsync<ChargeListResponse>($"{url}&filters={filters}&page=2", JsonOptions);
		next.ShouldNotBeNull();
		next.TotalCount.ShouldBe(1);
		next.Items.ShouldBeEmpty();
		var cleared = await Client.GetFromJsonAsync<ChargeListResponse>(url, JsonOptions);
		cleared.ShouldNotBeNull();
		cleared.TotalCount.ShouldBe(2);
	}
}
