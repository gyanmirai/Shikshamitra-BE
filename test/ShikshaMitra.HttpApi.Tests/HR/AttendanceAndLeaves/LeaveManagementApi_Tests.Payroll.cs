using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class LeaveManagementApi_Tests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Only_approved_leave_clears_payroll_reviews_in_the_affected_months(bool requiresApproval)
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var (yearStart, _) = await GetAcademicYearDateRangeAsync(AcademicYearId);
		var boundary = new DateTime(yearStart.Year, yearStart.Month, 1).AddMonths(2);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"LeavePayroll{Guid.NewGuid():N}", dateOfJoining: yearStart);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var policy = await CreateLeavePolicyFixtureAsync("Payroll", unpaidRequiresApproval: requiresApproval);
		await AssignLeavePolicyOverrideAsync(employee.Id, policy.Id, yearStart);

		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var months = Enumerable.Range(-2, 4)
			.Select(offset => boundary.AddMonths(offset).ToString("yyyy-MM", CultureInfo.InvariantCulture)).ToArray();
		await WithTenantAsync(async services =>
		{
			var snapshots = services.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>();
			var reviews = services.GetRequiredService<IRepository<PayrollRunReview, Guid>>();
			foreach (var month in months)
			{
				await snapshots.InsertAsync(new PayrollRunItemSnapshot(Guid.NewGuid(), tenantId, month, employee.Id));
				await reviews.InsertAsync(new PayrollRunReview(Guid.NewGuid(), tenantId, month, employee.Id, Guid.NewGuid(), DateTime.UtcNow));
			}
		});

		using var response = await SubmitLeaveAsync(admin, employee.Id, boundary.AddDays(-4), boundary.AddDays(3));
		response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
		var created = await response.Content.ReadFromJsonAsync<LeaveRequestCreatedResponse>(JsonOptions);
		created.ShouldNotBeNull();
		created.Status.ShouldBe(requiresApproval ? "PENDING" : "APPROVED");
		if (requiresApproval)
		{
			await AssertRemainingMonthsAsync(months);
			using var approval = await ApprovePendingAsync(admin, created.Id);
			approval.StatusCode.ShouldBe(HttpStatusCode.OK, await approval.Content.ReadAsStringAsync());
		}

		await AssertRemainingMonthsAsync([months[0], months[^1]]);

		Task AssertRemainingMonthsAsync(string[] expected) => WithTenantAsync(async services =>
		{
			var snapshots = services.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>();
			var reviews = services.GetRequiredService<IRepository<PayrollRunReview, Guid>>();
			(await snapshots.GetListAsync(x => x.EmployeeId == employee.Id))
				.Select(x => x.MonthYear).ShouldBe(expected, ignoreOrder: true);
			(await reviews.GetListAsync(x => x.EmployeeId == employee.Id))
				.Select(x => x.MonthYear).ShouldBe(expected, ignoreOrder: true);
		});
	}
}
