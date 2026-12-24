using System;
using System.Collections.Generic;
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
		// Exercise a full last page and a partial last page in separate schools.
		var a = await SeedSchoolAsync(first, 1000, 8100);
		var b = await SeedSchoolAsync(second, 275, 9200);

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
			const int size = 100;
			var received = new List<Guid>();
			for (var offset = 0; offset < employees.Length; offset += size)
			{
				var url = $"{Previews}/{id}/employees?pageSize={size}&page={offset / size}";
				var page = (await client.GetFromJsonAsync<RunPayrollResponse>(url, JsonOptions))!;
				page.TotalCount.ShouldBe(employees.Length);
				page.Items.Count.ShouldBe(Math.Min(size, employees.Length - offset));
				received.AddRange(page.Items.Select(x => x.EmployeeId));
			}
			received.Order().ShouldBe(employees.Order());
			foreach (var suffix in new[] { "", "/employees" })
			{
				using var denied = await client.GetAsync($"{Previews}/{foreignId}{suffix}");
				await denied.ShouldDenyWithoutDataAsync("employeeCount");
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
		await Task.WhenAll(
			VerifyRegisterAsync(first, a.Employees, month),
			VerifyRegisterAsync(second, b.Employees, month));
	}

	private static async Task VerifyRegisterAsync(HttpClient client, Guid[] employees, string month)
	{
		const int size = 100;
		var received = new List<Guid>();
		for (var page = 0; page <= (employees.Length - 1) / size + 1; page++)
		{
			var url = $"/api/payroll/run/register?month={month}&pageSize={size}&page={page}";
			var full = (await client.GetFromJsonAsync<RunPayrollResponse>(url, JsonOptions))!;
			var rows = (await client.GetFromJsonAsync<RunPayrollResponse>(url + "&rowsOnly=true", JsonOptions))!;
			full.TotalCount.ShouldBe(employees.Length);
			full.Items.Count.ShouldBe(Math.Clamp(employees.Length - page * size, 0, size));
			var ids = full.Items.Select(row => row.EmployeeId).ToArray();
			rows.RegisterRows!.Select(row => row.EmployeeId).ShouldBe(ids);
			received.AddRange(ids);
		}
		received.Order().ShouldBe(employees.Order());
	}

	private async Task UseIndependentReviewerAsync()
	{
		var reviewer = Guid.NewGuid();
		await WithDatabaseAsync(async db =>
		{
			db.Add(new IdentityUser(reviewer, $"review{reviewer:N}", $"{reviewer:N}@example.invalid", TenantId));
			db.Add(new UserScopeAssignment(Guid.NewGuid(), TenantId, userId: reviewer, description: "Independent reviewer"));
			await db.SaveChangesAsync();
		});
		Client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, reviewer.ToString());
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
