using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using PolicyPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Policies;

namespace ShikshaMitra.HR.Policies;

[Collection(ApiTestCollection.Name), TestModule(TestTraits.Modules.HR)]
public class HrEffectivePolicyImpactApi_Tests(IsolatedHrCalendarTestFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<IsolatedHrCalendarTestFactory>
{
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Preview_without_staff_read_shows_default_counts_and_requires_the_reviewed_request()
	{
		var start = DateTime.UtcNow.Date.AddDays(-1);
		var end = start.AddYears(1);
		Guid yearId;
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var year = await scope.ServiceProvider.GetRequiredService<AcademicYearManager>().CreateAsync(
				$"Policy impact {Guid.NewGuid():N}", start, end);
			await scope.ServiceProvider.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			yearId = year.Id;
			await unit.CompleteAsync();
		}

		using var created = await Client.PostAsJsonAsync("/api/hr/work-calendar-policies", new CreateUpdateWorkCalendarPolicyDto
		{
			AcademicYearId = yearId, Name = "Impact calendar", Status = "active", WeeklyOffPattern = "sunday",
			EffectiveFrom = start, EffectiveTo = end
		}, JsonOptions);
		created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
		var calendar = (await created.Content.ReadFromJsonAsync<WorkCalendarPolicyDto>(JsonOptions))!;
		var policy = new CreateUpdatePayrollPolicyDto
		{
			AcademicYearId = yearId, WorkCalendarPolicyId = calendar.Id, Name = "Impact default", Status = "active",
			IsDefault = true, DayCalculationType = "working-days", SaturdayWorkPolicy = "full-day"
		};
		using var setup = await Client.PostAsJsonAsync("/api/hr/payroll/policies", policy, JsonOptions);
		setup.StatusCode.ShouldBe(HttpStatusCode.OK, await setup.Content.ReadAsStringAsync());
		var payroll = (await setup.Content.ReadFromJsonAsync<PayrollPolicyDto>(JsonOptions))!;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "Impact", dateOfJoining: start, factory: Factory);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);

		using var editor = Factory.CreateClient();
		editor.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			string.Join(",", PolicyPermissions.PreviewImpact, PolicyPermissions.Edit));
		editor.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
		policy.Name = "Reviewed name";
		using var response = await editor.PostAsJsonAsync("/api/hr/policies/impact-preview", new HrPolicyImpactPreviewRequestDto
		{
			AcademicYearId = yearId, PolicyType = "payroll", PolicyId = payroll.Id, Action = "update", PayrollPolicy = policy
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var preview = (await response.Content.ReadFromJsonAsync<HrPolicyImpactPreviewDto>(JsonOptions))!;
		preview.AffectedEmployeeCount.ShouldBeGreaterThan(0);
		preview.AffectedEmployees.ShouldBeEmpty();
		preview.ConfirmationToken.ShouldNotBeNullOrWhiteSpace();
		editor.DefaultRequestHeaders.Add(HrPolicyImpactConfirmationService.HeaderName, preview.ConfirmationToken);
		var url = $"/api/hr/payroll/policies/{payroll.Id}";
		policy.Name = "Unreviewed change";
		using var mismatch = await editor.PutAsJsonAsync(url, policy, JsonOptions);
		mismatch.IsSuccessStatusCode.ShouldBeFalse();
		(await mismatch.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.HrPolicyImpactConfirmationInvalid);
		policy.Name = "Reviewed name";
		using var result = await editor.PutAsJsonAsync(url, policy, JsonOptions);
		result.StatusCode.ShouldBe(HttpStatusCode.OK, await result.Content.ReadAsStringAsync());
	}
}
