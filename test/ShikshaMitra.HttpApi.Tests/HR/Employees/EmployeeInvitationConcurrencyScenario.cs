using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Identity;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees;

internal sealed class EmployeeInvitationConcurrencyScenario(PayrollPostgresTestFactory factory)
	: ShikshaMitraApiTestBase(factory)
{
	public async Task RunAsync()
	{
		var email = $"invite-{Guid.NewGuid():N}@example.test";
		var otherTenant = await CreateSchoolAsync();
		using var other = Factory.CreateClient();
		other.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, otherTenant.ToString());

		using var foreign = Factory.CreateClient();
		foreign.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, otherTenant.ToString());
		(await foreign.GetAsync("/api/employee-applications")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var otherActor = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(otherTenant))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			await scope.ServiceProvider.GetRequiredService<IIdentityUserRepository>().InsertAsync(
				new IdentityUser(otherActor, $"operator-{otherActor:N}", $"operator-{otherActor:N}@example.test", otherTenant));
			await scope.ServiceProvider.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), otherTenant, userId: otherActor));
			await unit.CompleteAsync();
		}
		other.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, otherActor.ToString());

		factory.Barrier.Arm("INSERT INTO \"AppEmployeeApplications\"");
		var first = InviteAsync(Client, email);
		Task<HttpResponseMessage> competing;
		try
		{
			await factory.Barrier.Reached.WaitAsync(TimeSpan.FromSeconds(15));
			using var independent = await InviteAsync(other, email).WaitAsync(TimeSpan.FromSeconds(15));
			independent.StatusCode.ShouldBe(HttpStatusCode.Created);
			factory.Barrier.Observe("pg_advisory_xact_lock");
			competing = InviteAsync(Client, email.ToUpperInvariant());
			await factory.Barrier.Observed.WaitAsync(TimeSpan.FromSeconds(15));
		}
		finally
		{
			factory.Barrier.Release();
		}

		using var accepted = await first;
		accepted.StatusCode.ShouldBe(HttpStatusCode.Created);
		var firstInvitation = (await accepted.Content.ReadFromJsonAsync<EmployeeApplicationInviteDto>(JsonOptions))!;
		(await other.GetAsync($"/api/employee-applications/{firstInvitation.Application.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		using var rejected = await competing;
		await AssertDuplicateAsync(rejected);
		using var retry = await InviteAsync(Client, email);
		await AssertDuplicateAsync(retry);
		await AssertSingleInvitationAsync(Guid.Parse(TestAuthHandler.TestTenantId), email);
		await AssertSingleInvitationAsync(otherTenant, email);
	}

	private static Task<HttpResponseMessage> InviteAsync(HttpClient client, string email) =>
		client.PostAsJsonAsync("/api/employee-applications", new CreateEmployeeApplicationInviteDto
		{
			FirstName = "Synthetic", LastName = "Invitation", Email = email, MobileNo = "9876543210"
		}, JsonOptions);

	private static async Task AssertDuplicateAsync(HttpResponseMessage response)
	{
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await response.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.EmployeeApplicationEmailAlreadyInUse);
	}

	private async Task<Guid> CreateSchoolAsync()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var host = services.GetRequiredService<ICurrentTenant>().Change(null);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var school = await services.GetRequiredService<TenantManager>().CreateAsync($"Invite-{Guid.NewGuid():N}");
		await services.GetRequiredService<ITenantRepository>().InsertAsync(school, autoSave: true);
		await unit.CompleteAsync();
		return school.Id;
	}

	private async Task AssertSingleInvitationAsync(Guid tenantId, string email)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var records = await services.GetRequiredService<IRepository<EmployeeApplication, Guid>>()
			.GetListAsync(x => x.Email != null && x.Email.ToLower() == email);
		records.Count.ShouldBe(1);
		records[0].TenantId.ShouldBe(tenantId);
		await unit.CompleteAsync();
	}
}
