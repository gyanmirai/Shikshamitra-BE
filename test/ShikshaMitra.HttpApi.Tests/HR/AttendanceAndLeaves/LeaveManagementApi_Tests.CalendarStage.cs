using System;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveManagementApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Leave_calendar_filters_the_effective_stage_before_paging_and_preserves_staff_scope()
	{
		var first = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"First{Guid.NewGuid():N}", factory: Factory);
		var second = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Second{Guid.NewGuid():N}", factory: Factory);
		var unlinked = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Other{Guid.NewGuid():N}", factory: Factory);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var employees = services.GetRequiredService<IEmployeeRepository>();
			var profile = await employees.GetAsync(unlinked.Id);
			typeof(Employee).GetProperty(nameof(Employee.UserId))!.SetValue(profile, null);
			await employees.UpdateAsync(profile, autoSave: true);
			await unit.CompleteAsync();
		}

		var policy = await CreateLeavePolicyFixtureAsync("Stage");
		var rule = policy.Rules.Single(item => item.PaidType == "Paid");
		var (start, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var day = DateTime.SpecifyKind(FirstNonSunday(start.AddDays(1)), DateTimeKind.Utc);
		foreach (var id in new[] { first.Id, second.Id, unlinked.Id })
			await SeedPendingLeaveRequestAsync(id, policy.Id, rule.Id, LeavePaidType.Paid, day, "Calendar stage");

		var url = $"{BaseUrl}/calendar?academicYearId={AcademicYearId}&rangeStart={day:yyyy-MM-dd}" +
			$"&rangeEnd={day:yyyy-MM-dd}&leavePolicyId={policy.Id}&pageSize=1";
		var filtered = $"{url}&mediumStageId={Factory.SeededMediumStageId}";
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		(await admin.GetFromJsonAsync<LeaveManagementCalendarResultDto>(url, JsonOptions))!.TotalCount.ShouldBe(3);
		var ids = new Guid[2];
		for (var page = 1; page <= 2; page++)
		{
			var result = await admin.GetFromJsonAsync<LeaveManagementCalendarResultDto>($"{filtered}&page={page}", JsonOptions);
			result!.TotalCount.ShouldBe(2);
			var item = result.Items.ShouldHaveSingleItem();
			item.MediumStageId.ShouldBe(Factory.SeededMediumStageId);
			ids[page - 1] = item.EmployeeId;
		}
		ids.ShouldBe(new[] { first.Id, second.Id }, ignoreOrder: true);
		var unknown = await admin.GetFromJsonAsync<LeaveManagementCalendarResultDto>($"{url}&mediumStageId={Guid.NewGuid()}", JsonOptions);
		unknown!.TotalCount.ShouldBe(0);
		using var caller = CreateClientAs(first.UserId!.Value);
		caller.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		var mine = await caller.GetFromJsonAsync<LeaveManagementCalendarResultDto>(filtered, JsonOptions);
		mine!.TotalCount.ShouldBe(1);
		mine.Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(first.Id);
	}
}
