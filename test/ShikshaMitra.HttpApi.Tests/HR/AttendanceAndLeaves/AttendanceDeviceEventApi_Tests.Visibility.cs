using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceDeviceEventApi_Tests
{
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task School_wide_operator_cannot_submit_own_punch_or_recover_another_schools_event()
	{
		var employee = await CreateStaffAsync();
		var provider = Guid.NewGuid().ToString("N");
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var current = services.GetRequiredService<ICurrentTenant>();
		var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
		var other = Guid.NewGuid();
		var foreign = Guid.NewGuid();
		using (current.Change(other))
		{
			var ledger = services.GetRequiredService<IRepository<AttendanceDeviceEvent, Guid>>();
			await ledger.InsertAsync(new AttendanceDeviceEvent(foreign, other, Guid.NewGuid(), provider,
				"in", Guid.NewGuid(), DateTimeOffset.UtcNow, "in", TimeZoneInfo.Utc), true);
		}

		using var school = current.Change(tenant);
		var staff = await services.GetRequiredService<IRepository<Employee, Guid>>().GetAsync(employee);
		var actor = staff.UserId!.Value;
		var scopes = services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		await scopes.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenant, userId: actor,
			description: "Device operator fixture"), true);
		await services.GetRequiredService<IUserScopeService>().InvalidateUserScopeCacheAsync(actor);
		using var caller = CreateClientAs(actor);
		using var response = await caller.PostAsJsonAsync(Route,
			new { integrationProvider = provider, events = new[] { Punch(employee, "in", "08:00") } }, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var receipts = (await response.Content.ReadFromJsonAsync<JsonElement[]>())!;
		receipts.Single().GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.AttendanceSelfActionForbidden);
		var page = await caller.GetFromJsonAsync<JsonElement>($"{Route}?status=pending");
		page.GetProperty("items").EnumerateArray().Any(x => x.GetProperty("id").GetGuid() == foreign).ShouldBeFalse();
		using var retry = await caller.PostAsync($"{Route}/{foreign}/retry", null);
		retry.StatusCode.ShouldBe(HttpStatusCode.NotFound);

		var pending = (await SendAsync(provider, Punch(employee, "in", "08:00"))).Single();
		var ownEvent = pending.GetProperty("id").GetGuid();
		using var selfRetry = await caller.PostAsync($"{Route}/{ownEvent}/retry", null);
		selfRetry.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var independent = await SendAsync(provider, Punch(employee, "in", "08:00"));
		independent.Single().GetProperty("id").GetGuid().ShouldBe(ownEvent);
		independent.Single().GetProperty("status").GetString().ShouldBe("pending");
	}
}
