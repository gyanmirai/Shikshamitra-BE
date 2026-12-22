using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name), TestModule(TestTraits.Modules.HR)]
public class PayrollRegisterLayoutApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string Root = "/api/payroll/register-layouts";
	private static readonly string ViewPermissions = string.Join(",",
		ShikshaMitraSubmodulePermissions.HR.Reports.View,
		ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View);

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Personal_Layouts_Should_Preserve_Order_And_Stay_Private()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var reader = Factory.CreateClient();
		reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, ViewPermissions);
		var before = await reader.GetFromJsonAsync<PayrollRegisterLayoutsDto>(Root, JsonOptions);
		before!.CanManageSchool.ShouldBeFalse();
		var input = new PayrollRegisterSavedLayout(["employeeCode", "netPay", "designation"], before.Personal?.ConcurrencyStamp);
		var saved = await reader.PutAsJsonAsync(Root + "/personal", input, JsonOptions);
		saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		var fresh = await reader.GetFromJsonAsync<PayrollRegisterLayoutsDto>(Root, JsonOptions);
		fresh!.Personal!.Columns.ShouldBe(input.Columns);
		fresh.School.Columns.ShouldBe(before.School.Columns);
		await reader.PutAsJsonAsync(Root + "/personal", input, JsonOptions).ShouldRejectAsync(HRErrorCodes.PayslipConflict);
		(await reader.PutAsJsonAsync(Root + "/school", input, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var invalid = input with { Columns = ["fullAccountNumber"], ConcurrencyStamp = fresh.Personal.ConcurrencyStamp };
		await reader.PutAsJsonAsync(Root + "/personal", invalid, JsonOptions).ShouldRejectAsync(HRErrorCodes.ReportDesignInvalid);

		var otherId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using (var services = Factory.Services.CreateScope())
		using (services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
		using (var unit = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true))
		{
			var suffix = otherId.ToString("N");
			await services.ServiceProvider.GetRequiredService<IIdentityUserRepository>()
				.InsertAsync(new IdentityUser(otherId, "layout-" + suffix, suffix + "@example.invalid", tenantId));
			await unit.CompleteAsync();
		}
		using var other = Factory.CreateClient();
		other.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, otherId.ToString());
		other.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, ViewPermissions);
		(await other.GetFromJsonAsync<PayrollRegisterLayoutsDto>(Root, JsonOptions))!.Personal.ShouldBeNull();
	}
}
