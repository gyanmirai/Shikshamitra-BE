using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll;

public partial class PayrollPreviewPostgres_Tests
{
	[PayrollPostgresFact]
	public async Task Concurrent_tenants_deduplicate_and_publish_independent_same_month_previews()
	{
		const string month = "2026-08";
		using var first = Factory.CreateClient();
		using var second = Factory.CreateClient();
		var a = await SeedSchoolAsync(first, 51, 8100);
		var b = await SeedSchoolAsync(second, 75, 8200);

		async Task<Guid> StartSchoolAsync(HttpClient client, int count)
		{
			var ids = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
			{
				using var response = await client.PostAsJsonAsync(Previews, new { month });
				response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
				var run = (await response.Content.ReadFromJsonAsync<PayrollPreviewStatusDto>(JsonOptions))!;
				run.EmployeeCount.ShouldBe(count);
				return run.Id;
			}));
			return ids.Distinct().Single();
		}

		var runs = await Task.WhenAll(StartSchoolAsync(first, a.Employees.Length), StartSchoolAsync(second, b.Employees.Length));
		runs[0].ShouldNotBe(runs[1]);
		foreach (var id in runs)
		{
			await WithDatabaseAsync(async db =>
			{
				var jobs = await db.Database.SqlQueryRaw<int>(
					"""SELECT COUNT(*)::int AS "Value" FROM "AbpBackgroundJobs" WHERE "JobArgs" LIKE {0}""",
					$"%{id}%").SingleAsync();
				jobs.ShouldBe(1);
			});
		}

		async Task VerifyAsync(HttpClient client, Guid id, Guid foreignId, Guid[] employees)
		{
			var status = (await client.GetFromJsonAsync<PayrollPreviewStatusDto>($"{Previews}/{id}", JsonOptions))!;
			status.Status.ShouldBe("SUCCEEDED", status.ErrorCode ?? status.ErrorMessage);
			status.IsCurrent.ShouldBeTrue();
			var page = (await client.GetFromJsonAsync<RunPayrollResponse>($"{Previews}/{id}/employees?pageSize=100", JsonOptions))!;
			page.TotalCount.ShouldBe(employees.Length);
			page.Items.Select(x => x.EmployeeId).Order().ShouldBe(employees.Order());
			foreach (var suffix in new[] { "", "/employees" })
			{
				using var denied = await client.GetAsync($"{Previews}/{foreignId}{suffix}");
				denied.StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
			}
		}

		// Hold the first tenant inside calculation while the other must finish the same month.
		factory.Barrier.Arm();
		var held = ExecuteAsync(runs[0], a.Tenant);
		try
		{
			var reached = factory.Barrier.Reached;
			(await Task.WhenAny(reached, held).WaitAsync(TimeSpan.FromSeconds(20))).ShouldBeSameAs(reached);
			await ExecuteAsync(runs[1], b.Tenant).WaitAsync(TimeSpan.FromSeconds(20));
			await VerifyAsync(second, runs[1], runs[0], b.Employees);
		}
		finally
		{
			factory.Barrier.Release();
			await held;
		}
		await VerifyAsync(first, runs[0], runs[1], a.Employees);
	}

	private async Task<(Guid Tenant, Guid[] Employees)> SeedSchoolAsync(HttpClient client, int count, int batch)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		Guid school;
		using (services.GetRequiredService<ICurrentTenant>().Change(null))
		using (var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var tenant = await services.GetRequiredService<TenantManager>().CreateAsync($"Payroll-{Guid.NewGuid():N}");
			await services.GetRequiredService<ITenantRepository>().InsertAsync(tenant, autoSave: true);
			school = tenant.Id;
			await uow.CompleteAsync();
		}
		var user = Guid.NewGuid();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, school.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, user.ToString());
		var role = Guid.NewGuid();
		var policy = new EsiPolicy(Guid.NewGuid(), school, "Standard ESIC", "STANDARD_ESIC", true);
		Guid[] employees = [];
		await WithDatabaseAsync(async db =>
		{
			db.Add(policy);
			db.Add(new StatutoryRuleVersion(Guid.NewGuid(), school, StatutorySchemeCodes.EmployeeStateInsurance,
				"IN-GJ", 1, new DateTime(2025, 11, 21), null, 10, 21_000m, 25_000m, 0.75m, 3.25m, 50m, 15m,
				StatutoryRoundingPolicy.NextHigherRupee, "https://example.invalid/esi", new DateTime(2026, 1, 1),
				esiPolicyId: policy.Id));
			db.Add(new IdentityRole(role, "Synthetic staff", school));
			db.Add(new IdentityUser(user, $"operator{batch}", $"operator{batch}@example.invalid", school));
			db.Add(new UserScopeAssignment(Guid.NewGuid(), school, userId: user, description: "School payroll operator"));
			await db.SaveChangesAsync();
		}, school);
		await ExpandSyntheticPopulationAsync(count, batch, school, role, policy.Id);
		await WithDatabaseAsync(async db =>
		{
			employees = await db.Set<Employee>().Where(x => x.TenantId == school).Select(x => x.Id).ToArrayAsync();
			employees.Length.ShouldBe(count);
		}, school);
		return (school, employees);
	}
}
