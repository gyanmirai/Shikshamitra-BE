using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsProfessionalTax;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name), TestModule(TestTraits.Modules.HR)]
public class ProfessionalTaxSavePostgres_Tests(ITestOutputHelper output)
{
	[PayrollPostgresFact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Concurrent_creates_and_updates_reject_intersecting_slabs()
	{
		using var factory = new PayrollPostgresTestFactory();
		await new Scenario(factory, output).RunAsync();
	}

	private sealed class Scenario(PayrollPostgresTestFactory factory, ITestOutputHelper output)
		: ShikshaMitraApiTestBase(factory)
	{
		private const string Url = "/api/payroll/professional-taxes";
		private const string OverlapCode = "HR:Payroll:ProfessionalTaxSlabOverlap";
		private const int FixtureYear = 2020; // The shared test tenant's seed slabs start in 2022.

		public async Task RunAsync()
		{
			Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
				$"{Permissions.View},{Permissions.Add}");
			var january = Input(1, 3);
			var february = Input(2, 4);
			await ExpectOneSaveAsync("create", () => Client.PostAsJsonAsync(Url, january, JsonOptions),
				() => Client.PostAsJsonAsync(Url, february, JsonOptions), HttpStatusCode.Created);
			var nonoverlap = await PostAndReadAsync<ProfessionalTaxDto>(Url, Input(4, 5));
			nonoverlap.EffectiveFrom.ShouldBe(new DateTime(FixtureYear, 4, 1));

			var june = await PostAndReadAsync<ProfessionalTaxDto>(Url, Input(6, 7));
			var october = await PostAndReadAsync<ProfessionalTaxDto>(Url, Input(10, 11));
			await ExpectOneSaveAsync("update", () => Client.PutAsJsonAsync($"{Url}/{june.Id}", Input(6, 9), JsonOptions),
				() => Client.PutAsJsonAsync($"{Url}/{october.Id}", Input(8, 11), JsonOptions), HttpStatusCode.OK);

			var stored = await GetAndReadAsync<PagedResultDto<ProfessionalTaxDto>>($"{Url}?pageSize=100");
			var testSlabs = stored.Items.Where(slab => slab.EffectiveFrom.Year == FixtureYear).OrderBy(slab => slab.EffectiveFrom).ToArray();
			testSlabs.Length.ShouldBe(4);
			for (var index = 1; index < testSlabs.Length; index++)
				testSlabs[index - 1].EffectiveTo!.Value.ShouldBeLessThan(testSlabs[index].EffectiveFrom);
		}

		private async Task ExpectOneSaveAsync(string action, Func<Task<HttpResponseMessage>> firstSave,
			Func<Task<HttpResponseMessage>> secondSave, HttpStatusCode successStatus)
		{
			using var scope = factory.Services.CreateScope();
			using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
			await scope.ServiceProvider.GetRequiredService<IPayrollInputRevisionStore>().LockAsync();
			// Both real HTTP requests reach the held fence before either may commit a slab.
			factory.Barrier.Observe("INSERT INTO \"HR_PayrollInputRevisions\"", count: 2);
			var stopwatch = Stopwatch.StartNew();
			var first = firstSave();
			var second = secondSave();
			var atFence = factory.Barrier.Observed;
			(await Task.WhenAny(atFence, first, second).WaitAsync(TimeSpan.FromSeconds(30)))
				.ShouldBeSameAs(atFence, "Both saves must reach the held revision fence before either can complete.");
			first.IsCompleted.ShouldBeFalse();
			second.IsCompleted.ShouldBeFalse();
			var waitMs = stopwatch.Elapsed.TotalMilliseconds;
			await unit.CompleteAsync();
			using var firstResponse = await first.WaitAsync(TimeSpan.FromSeconds(45));
			using var secondResponse = await second.WaitAsync(TimeSpan.FromSeconds(45));
			HttpResponseMessage[] responses = [firstResponse, secondResponse];
			var statusCodes = string.Join(", ", responses.Select(response => (int)response.StatusCode));
			output.WriteLine($"{action}: statuses {statusCodes}; both at fence after {waitMs:F1} ms; pair complete in {stopwatch.Elapsed.TotalMilliseconds:F1} ms");
			responses.Count(response => response.StatusCode == successStatus).ShouldBe(1, $"HTTP responses: {statusCodes}");
			var rejection = responses.Single(response => response.StatusCode != successStatus);
			rejection.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			(await rejection.Content.ReadAsStringAsync()).ShouldContain(OverlapCode);
		}

		private static CreateUpdateProfessionalTaxDto Input(int startsInMonth, int endsBeforeMonth) => new()
		{
			EffectiveFrom = new DateTime(FixtureYear, startsInMonth, 1),
			EffectiveTo = new DateTime(FixtureYear, endsBeforeMonth, 1).AddDays(-1),
			FromSalary = 20_000m,
			ToSalary = 29_999m,
			TaxAmount = 150m
		};
	}
}
