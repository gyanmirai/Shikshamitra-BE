using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Collection(ApiTestCollection.Name)]
public class HostTenantHrAvailabilityPostgres_Tests
{
	[PayrollPostgresFact]
	public async Task A_pause_waits_for_the_admitted_school_and_the_other_school_keeps_writing()
	{
		using var factory = new PayrollPostgresTestFactory();
		await new Scenario(factory).RunAsync();
	}

	private sealed class Scenario(PayrollPostgresTestFactory factory) : ShikshaMitraApiTestBase(factory)
	{
		private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
		private const string HostUrl = "/api/host/tenants";

		public async Task RunAsync()
		{
			var actorId = Guid.NewGuid();
			await InSchoolAsync(null, async services =>
				await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(
					new IdentityUser(actorId, "synthetic.host", "synthetic.host@example.test")));
			using var host = ClientFor(null, actorId);
			var first = await CreateSchoolAsync(host, "HRPAYQA01");
			var second = await CreateSchoolAsync(host, "HRPAYQA02");
			using var firstSchool = await SchoolAdminAsync(first);
			using var secondSchool = await SchoolAdminAsync(second);
			var firstAvailability = $"{HostUrl}/{first.Id}/hr-availability";
			var secondAvailability = $"{HostUrl}/{second.Id}/hr-availability";
			var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
			var dayLock = $"/api/hr/attendance/take-attendance/day/lock?attendanceDate={date:yyyy-MM-dd}";
			(await host.GetFromJsonAsync<HrAvailabilityDto>(firstAvailability)).ShouldBe(new(true, "productDefault", Guid.Empty));
			(await host.GetFromJsonAsync<HrAvailabilityDto>(secondAvailability)).ShouldBe(new(true, "productDefault", Guid.Empty));
			using var scope = Factory.Services.CreateScope();
			using var school = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(first.Id);
			using var writer = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
			(await scope.ServiceProvider.GetRequiredService<HrAvailabilityWriteGuard>().LockAndEnsureAvailableAsync()).ShouldBe(Guid.Empty);

			factory.Barrier.Observe("HR_PayrollInputRevisions");
			Task<HttpResponseMessage> pause;
			using (ExecutionContext.SuppressFlow())
				pause = Task.Run(() => host.PutAsJsonAsync(firstAvailability, new UpdateHrAvailabilityInput
				{
					IsAvailable = false, ExpectedRevision = Guid.Empty, Reason = "Synthetic concurrency check"
				}));
			try
			{
				await factory.Barrier.Observed.WaitAsync(Timeout);
				pause.IsCompleted.ShouldBeFalse();
				Task<HttpResponseMessage> otherSchoolWrite;
				using (ExecutionContext.SuppressFlow())
					otherSchoolWrite = Task.Run(() => secondSchool.PostAsync(dayLock, null));
				using var completed = await otherSchoolWrite.WaitAsync(Timeout);
				completed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await completed.Content.ReadAsStringAsync());
				await writer.CompleteAsync();
			}
			finally
			{
				writer.Dispose();
			}
			using var paused = await pause.WaitAsync(Timeout);
			paused.StatusCode.ShouldBe(HttpStatusCode.OK, await paused.Content.ReadAsStringAsync());
			var pausedState = (await paused.Content.ReadFromJsonAsync<HrAvailabilityDto>())!;
			using var blocked = await firstSchool.PostAsync(dayLock, null);
			blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
			(await blocked.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.AttendanceWritesPaused);
			(await secondSchool.DeleteAsync(dayLock)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
			factory.Barrier.FailNextCommand("INSERT INTO \"TenantHrAvailabilityChanges\"");
			using var failedResume = await host.PutAsJsonAsync(firstAvailability, new UpdateHrAvailabilityInput
			{
				IsAvailable = true, ExpectedRevision = pausedState.Revision, Reason = "Synthetic audit failure"
			});
			failedResume.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
			(await host.GetFromJsonAsync<HrAvailabilityDto>(firstAvailability)).ShouldBe(pausedState);
			await InSchoolAsync(null, async services =>
			{
				var audit = await services.GetRequiredService<IRepository<TenantHrAvailabilityChange, Guid>>()
					.GetListAsync(change => change.TargetTenantId == first.Id);
				audit.Count.ShouldBe(1);
				audit[0].CreatorId.ShouldBe(actorId);
				var tenants = services.GetRequiredService<ITenantRepository>();
				var corrupted = await tenants.GetAsync(second.Id);
				corrupted.SetProperty(HostTenantConsts.HrAvailabilityStateProperty, false);
				await tenants.UpdateAsync(corrupted);
			});
			using var unavailable = await secondSchool.PostAsync(dayLock, null);
			unavailable.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
			(await unavailable.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.AttendanceAvailabilityUnavailable);
		}

		private HttpClient ClientFor(Guid? schoolId, Guid userId)
		{
			var client = Factory.CreateClient();
			client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, schoolId?.ToString() ?? "host");
			client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, userId.ToString());
			client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "admin");
			return client;
		}

		private async Task<HttpClient> SchoolAdminAsync(HostTenantDto school)
		{
			var id = Guid.Empty;
			await InSchoolAsync(school.Id, async services =>
				id = (await services.GetRequiredService<IdentityUserManager>().FindByNameAsync("admin"))!.Id);
			return ClientFor(school.Id, id);
		}

		private static async Task<HostTenantDto> CreateSchoolAsync(HttpClient client, string code)
		{
			using var response = await client.PostAsJsonAsync(HostUrl, new CreateHostTenantInput
			{
				Name = code, InstituteName = $"Synthetic {code}", Email = $"{code}@example.test",
				ContactNumber = "9876543210", Address1 = "Synthetic Road", City = "Surat",
				State = "Gujarat", Country = "India", PostalCode = "395001",
				AdminEmailAddress = $"admin@{code}.example.test", AdminPassword = $"Qa!{Guid.NewGuid():N}9"
			});
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<HostTenantDto>())!;
		}

		private async Task InSchoolAsync(Guid? schoolId, Func<IServiceProvider, Task> action)
		{
			using var scope = Factory.Services.CreateScope();
			using var school = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(schoolId);
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
			await action(scope.ServiceProvider);
			await unit.CompleteAsync();
		}
	}
}
