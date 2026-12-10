using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Settings.TransactionCategories.Dtos;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Accounts.Transactions.Dtos;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Finance.Accounts;

[Collection(FinanceRoutingApiTestCollection.Name)]
public class IncomeCategoryDeletionApi_Tests(FinanceRoutingApiTestFactory factory)
	: ShikshaMitraApiTestBase(factory)
{
	[Theory]
	[InlineData("income", TransactionType.Income)]
	[InlineData("expense", TransactionType.Expense)]
	public async Task Category_versions_preserve_transaction_pins_and_update_only_existing_display_labels(
		string kind, TransactionType transactionType)
	{
		await EnsureAcademicScopeAsync();
		var yearId = Factory.SeededAcademicYearId;
		var settingsUrl = $"/api/{kind}-categories";
		var transactionsUrl = $"/api/{kind}s?academicYearId={yearId}";
		var originalName = $"Version {Guid.NewGuid():N}"[..21];
		var category = await PostAndReadAsync<TransactionCategoryResponse>($"{settingsUrl}?academicYearId={yearId}",
			new { name = originalName, tags = new[] { "old tag" } });
		var transactionId = Guid.NewGuid();
		var transactionName = $"Versioned transaction {Guid.NewGuid():N}";
		await WithTenantUowAsync(async services =>
		{
			var transaction = new Transaction(transactionId, Guid.Parse(TestAuthHandler.TestTenantId), yearId,
				category.Id, transactionName, null, 42m, 0, DateTime.UtcNow, transactionType: transactionType);
			transaction.SetManualRouting(originalName, null, null, null);
			await services.GetRequiredService<IRepository<Transaction, Guid>>().InsertAsync(transaction, autoSave: true);
		});
		async Task<TransactionListItem> ReadTransactionAsync() =>
			(await GetAndReadAsync<TransactionListResponse>($"{transactionsUrl}&search={Uri.EscapeDataString(transactionName)}"))
				.Items.Single(item => item.Id == transactionId);

		var originalPath = $"{settingsUrl}/{category.Id}";
		var futureResponse = await Client.PutAsJsonAsync(originalPath, new UpdateTransactionCategoryRequest
		{
			Name = $"{originalName} Future", Tags = ["future tag"], ConcurrencyStamp = category.ConcurrencyStamp
		}, JsonOptions);
		futureResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await futureResponse.Content.ReadAsStringAsync());
		var future = (await futureResponse.Content.ReadFromJsonAsync<TransactionCategoryResponse>(JsonOptions))!;
		future.Id.ShouldNotBe(category.Id);
		future.RevisionFamilyId.ShouldBe(category.Id);
		future.Code.ShouldBe(category.Code);
		future.Version.ShouldBe(2);
		(await ReadTransactionAsync()).CategoryName.ShouldBe(originalName);
		var original = await GetAndReadAsync<TransactionCategoryResponse>(originalPath);
		original.Name.ShouldBe(originalName);
		original.Tags.ShouldBe(["old tag"]);
		original.IsCurrentVersion.ShouldBeFalse();

		var versionPath = $"{settingsUrl}/{future.Id}";
		var impact = await GetAndReadAsync<TransactionCategoryVersionImpactResponse>($"{versionPath}/version-impact");
		impact.UpdatableTransactionCount.ShouldBe(1);
		impact.UsageAreas.ShouldContain("Transactions");
		var input = new UpdateTransactionCategoryRequest
		{
			Name = $"{originalName} Display", Tags = ["display tag"], ConcurrencyStamp = future.ConcurrencyStamp,
			UpdateExistingUses = true, ExpectedExistingUseCount = 1, ExistingUsesToken = new string('0', 64),
			ChangeReason = "Update the presentation label for existing transactions."
		};
		var stale = await Client.PutAsJsonAsync(versionPath, input, JsonOptions);
		stale.StatusCode.ShouldBe(HttpStatusCode.Conflict, await stale.Content.ReadAsStringAsync());
		input.ExistingUsesToken = impact.ExistingUsesToken;
		var applied = await Client.PutAsJsonAsync(versionPath, input, JsonOptions);
		applied.StatusCode.ShouldBe(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
		var latest = (await applied.Content.ReadFromJsonAsync<TransactionCategoryResponse>(JsonOptions))!;
		var after = await ReadTransactionAsync();
		after.CategoryName.ShouldBe(input.Name);
		after.CategoryId.ShouldBe(category.Id);
		after.Amount.ShouldBe(42m);
		await WithTenantUowAsync(async services =>
		{
			var transaction = await services.GetRequiredService<IRepository<Transaction, Guid>>().GetAsync(transactionId);
			transaction.CategoryNameSnapshot.ShouldBe(originalName);
		});
		var current = await GetAndReadAsync<PaginatedTransactionCategoryResponse>(
			$"{settingsUrl}?academicYearId={yearId}&search={Uri.EscapeDataString(originalName)}");
		current.Items.Single().Id.ShouldBe(latest.Id);
		var history = await GetAndReadAsync<JsonElement>($"{settingsUrl}/{latest.Id}/versions");
		history.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid())
			.ShouldContain(category.Id);
		var routing = await GetAndReadAsync<JsonElement>($"/api/finance-routing-options?academicYearId={yearId}&operation={kind}-entry");
		var options = routing.GetProperty($"{kind}Categories").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
		options.ShouldContain(latest.Id);
		options.ShouldNotContain(category.Id);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Unused_income_category_can_only_be_deleted_after_deactivation(bool deactivate)
	{
		// The first audited request can spend additional time compiling queries on a cold test host.
		Client.Timeout = TimeSpan.FromMinutes(3);
		await EnsureAcademicScopeAsync();
		var created = await CreateCategoryAsync();
		var id = created.GetProperty("id").GetGuid();
		created.GetProperty("isActive").GetBoolean().ShouldBeTrue();
		created.GetProperty("isUsedInDownstream").GetBoolean().ShouldBeFalse();
		created.GetProperty("deletionBlockedReason").GetString().ShouldBe("Deactivate this category before deleting it.");
		created.GetProperty("canDelete").GetBoolean().ShouldBeFalse();
		if (deactivate)
			await DeactivateCategoryAsync(created);
		var detail = await GetAndReadAsync<JsonElement>($"/api/income-categories/{id}");
		detail.GetProperty("canDelete").GetBoolean().ShouldBe(deactivate);
		var list = await GetAndReadAsync<JsonElement>($"/api/income-categories?academicYearId={Factory.SeededAcademicYearId}&search={Uri.EscapeDataString(created.GetProperty("name").GetString()!)}");
		list.GetProperty("items").EnumerateArray().Single().GetProperty("canDelete").GetBoolean().ShouldBe(deactivate);

		var response = await Client.DeleteAsync($"/api/income-categories/{id}");
		if (deactivate)
		{
			response.EnsureSuccessStatusCode();
			(await Client.GetAsync($"/api/income-categories/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		}
		else
		{
			response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
			var problem = await response.Content.ReadAsStringAsync();
			problem.ShouldContain("Finance:Accounts:Settings:ActiveRecordCannotBeDeleted");
			problem.ShouldContain("Deactivate");
			(await Client.GetAsync($"/api/income-categories/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
		}
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Deletion_rechecks_new_dependencies_and_preserves_referenced_category(bool activeFeeHead)
	{
		await EnsureAcademicScopeAsync();
		var category = await CreateCategoryAsync();
		var id = category.GetProperty("id").GetGuid();
		if (!activeFeeHead)
		{
			await DeactivateCategoryAsync(category);
			var beforeReference = await GetAndReadAsync<JsonElement>($"/api/income-categories/{id}");
			beforeReference.GetProperty("canDelete").GetBoolean().ShouldBeTrue();
		}
		await WithTenantUowAsync(async provider =>
		{
			var categories = provider.GetRequiredService<IRepository<FeeCategory, Guid>>();
			var feeCategory = await categories.InsertAsync(new FeeCategory(Guid.NewGuid(),
				Guid.Parse(TestAuthHandler.TestTenantId), Factory.SeededAcademicYearId, $"Deletion {Guid.NewGuid():N}", null), autoSave: true);
			var head = new FeeHead(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId),
				Factory.SeededAcademicYearId, feeCategory.Id, "Linked fee head", null, false, null, id);
			if (!activeFeeHead) head.SetActiveStatus(false, "Historical dependency");
			await provider.GetRequiredService<IRepository<FeeHead, Guid>>().InsertAsync(head, autoSave: true);
		});
		if (activeFeeHead) await DeactivateCategoryAsync(category);

		var response = await Client.DeleteAsync($"/api/income-categories/{id}");
		response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var problem = await response.Content.ReadAsStringAsync();
		problem.ShouldContain("Finance:Accounts:Settings:CategoryInUse");
		problem.ShouldContain("Used by fee heads.");
		var detail = await GetAndReadAsync<JsonElement>($"/api/income-categories/{id}");
		detail.GetProperty("isActive").GetBoolean().ShouldBeFalse();
		detail.GetProperty("isUsedInDownstream").GetBoolean().ShouldBeTrue();
		detail.GetProperty("deletionBlockedReason").GetString().ShouldBe("Used by fee heads.");
		detail.GetProperty("canDelete").GetBoolean().ShouldBeFalse();
	}

	[Fact]
	public async Task A_charge_category_mapping_alone_blocks_income_category_deletion()
	{
		await EnsureAcademicScopeAsync();
		var created = await CreateCategoryAsync();
		var id = created.GetProperty("id").GetGuid();
		await WithTenantUowAsync(async provider =>
		{
			var chargeCategory = new ChargeCategory(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId),
				Factory.SeededAcademicYearId, $"Mapped {Guid.NewGuid():N}", false, null);
			chargeCategory.SetAccountingMapping(id);
			await provider.GetRequiredService<IRepository<ChargeCategory, Guid>>()
				.InsertAsync(chargeCategory, autoSave: true);
		});

		var detail = await GetAndReadAsync<JsonElement>($"/api/income-categories/{id}");
		detail.GetProperty("isUsedInDownstream").GetBoolean().ShouldBeTrue();
		detail.GetProperty("deletionBlockedReason").GetString().ShouldBe("Used by charge categories.");
		detail.GetProperty("canDelete").GetBoolean().ShouldBeFalse();
		var response = await Client.DeleteAsync($"/api/income-categories/{id}");
		response.IsSuccessStatusCode.ShouldBeFalse();
		(await response.Content.ReadAsStringAsync()).ShouldContain("Finance:Accounts:Settings:CategoryInUse");
	}

	[Theory]
	[InlineData(CollectionPolicyStatus.Active)]
	[InlineData(CollectionPolicyStatus.Draft)]
	public async Task A_collection_policy_mapping_alone_blocks_income_category_deletion(CollectionPolicyStatus status)
	{
		await EnsureAcademicScopeAsync();
		var created = await CreateCategoryAsync();
		var id = created.GetProperty("id").GetGuid();
		await WithTenantUowAsync(async provider =>
		{
			var model = new CollectionPolicyUpdateModelBuilder
			{
				PolicyName = $"Delete {Guid.NewGuid():N}", PolicyCode = Guid.NewGuid().ToString("N"), Status = status
			}.Build() with { LateFeeIncomeCategoryId = id };
			await provider.GetRequiredService<IRepository<CollectionPolicy, Guid>>()
				.InsertAsync(new CollectionPolicy(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId),
					Factory.SeededAcademicYearId, model), autoSave: true);
		});

		var response = await Client.DeleteAsync($"/api/income-categories/{id}");
		response.IsSuccessStatusCode.ShouldBeFalse();
		(await response.Content.ReadAsStringAsync()).ShouldContain("Finance:Accounts:Settings:CategoryInUse");
		var detail = await GetAndReadAsync<JsonElement>($"/api/income-categories/{id}");
		detail.GetProperty("deletionBlockedReason").GetString().ShouldBe("Used by collection policies.");
		detail.GetProperty("canDelete").GetBoolean().ShouldBeFalse();
	}

	[Fact]
	public async Task Income_with_a_transaction_cannot_be_deleted()
	{
		await EnsureAcademicScopeAsync();
		var category = await CreateCategoryAsync();
		var id = category.GetProperty("id").GetGuid();
		await WithTenantUowAsync(async provider =>
		{
			await provider.GetRequiredService<IRepository<ShikshaMitra.Finance.Accounts.Incomes.Transaction, Guid>>()
				.InsertAsync(new ShikshaMitra.Finance.Accounts.Incomes.Transaction(Guid.NewGuid(),
					Guid.Parse(TestAuthHandler.TestTenantId), Factory.SeededAcademicYearId, id,
					"Donation", [], 10m, 0, DateTime.UtcNow), autoSave: true);
		});

		var response = await Client.DeleteAsync($"/api/income-categories/{id}");
		response.IsSuccessStatusCode.ShouldBeFalse();
		(await response.Content.ReadAsStringAsync()).ShouldContain("Finance:Accounts:Settings:CategoryInUse");
		var detail = await GetAndReadAsync<JsonElement>($"/api/income-categories/{id}");
		detail.GetProperty("deletionBlockedReason").GetString().ShouldBe("Used by transactions.");
		detail.GetProperty("canDelete").GetBoolean().ShouldBeFalse();
	}

	[Fact]
	public async Task Income_view_permission_does_not_allow_deletion()
	{
		await EnsureAcademicScopeAsync();
		var category = await CreateCategoryAsync();
		using var viewer = Factory.CreateClient();
		viewer.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "accountant");
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			"Finance.Accounts.Settings.IncomeCategory.View");
		(await viewer.DeleteAsync($"/api/income-categories/{category.GetProperty("id").GetGuid()}"))
			.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task Expense_categories_still_require_deactivation_before_deletion()
	{
		await EnsureAcademicScopeAsync();
		var category = await PostAndReadAsync<JsonElement>($"/api/expense-categories?academicYearId={Factory.SeededAcademicYearId}",
			new { name = $"Exp {Guid.NewGuid():N}", tags = Array.Empty<string>() });
		category.GetProperty("canDelete").GetBoolean().ShouldBeFalse();
		category.GetProperty("isUsedInDownstream").GetBoolean().ShouldBeFalse();
		category.GetProperty("deletionBlockedReason").GetString().ShouldBe("Deactivate this category before deleting it.");
		var response = await Client.DeleteAsync($"/api/expense-categories/{category.GetProperty("id").GetGuid()}");
		response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var problem = await response.Content.ReadAsStringAsync();
		problem.ShouldContain("Finance:Accounts:Settings:ActiveRecordCannotBeDeleted");
		problem.ShouldContain("Deactivate");
	}

	private Task<JsonElement> CreateCategoryAsync() => PostAndReadAsync<JsonElement>(
		$"/api/income-categories?academicYearId={Factory.SeededAcademicYearId}",
		new { name = $"Del {Guid.NewGuid():N}", tags = Array.Empty<string>() });

	private async Task DeactivateCategoryAsync(JsonElement category)
	{
		var id = category.GetProperty("id").GetGuid();
		var response = await Client.PatchAsJsonAsync($"/api/income-categories/{id}/status", new
		{
			isActive = false,
			deactivationReason = "Unused test category",
			concurrencyStamp = category.GetProperty("concurrencyStamp").GetString()
		});
		response.EnsureSuccessStatusCode();
	}

	private Task EnsureAcademicScopeAsync() => WithTenantUowAsync(async provider =>
	{
		var students = provider.GetRequiredService<IRepository<Student, Guid>>();
		if (!await students.AnyAsync(x => x.AcademicYearId == Factory.SeededAcademicYearId))
			await students.InsertAsync(new Student(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId),
				"Accounts", null, "Deletion", Factory.SeededAcademicYearId, Factory.SeededBoardId,
				Factory.SeededMediumId, Factory.SeededMediumStageId, Factory.SeededStandardId,
				Factory.SeededDivisionId), autoSave: true);
	});

	private async Task WithTenantUowAsync(Func<IServiceProvider, Task> action)
	{
		using var scope = Factory.Services.CreateScope();
		var provider = scope.ServiceProvider;
		using (provider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		using (var uow = provider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			await action(provider);
			await uow.CompleteAsync();
		}
	}
}
