using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using static ShikshaMitra.HR.Payroll.EsiPayrollWorkflowScenario;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
[Trait("Database", "PostgreSQL")]
public class FinalSettlementPayroll_Tests
{
	[RehirePayrollPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Final_dues_join_the_last_payroll_and_forgotten_dues_use_a_later_one()
	{
		using var factory = new RehirePayrollPostgresTestFactory();
		var workflow = new EsiPayrollWorkflowScenario(factory);
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		await PayrollTestHelper.SetSchoolProfileForTestAsync(factory, "Synthetic Settlement School", "Synthetic Road, Ahmedabad, Gujarat");
		await workflow.ConfigureAsync(false);
		var today = EmployeeTestHelper.SchoolToday;
		var current = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var month = current.AddMonths(-1);
		var gross = DateTime.DaysInMonth(month.Year, month.Month) * 1000m;
		var id = (await EmployeeTestHelper.CreateEmployeeAsync(workflow.Api, "FinalDues", dateOfJoining: month.AddMonths(-1))).Id;
		await LeaveEncashmentPayroll_Tests.AssignPoliciesAsync(factory, await YearAsync(factory, month), id);
		await workflow.SaveCompensationAsync(id, month, "GROSS", gross);
		await RequireSuccess(await workflow.ActivateAsync(id));
		await workflow.SeedAttendanceAsync(id, month);
		var lastDay = DateOnly.FromDateTime(month).AddDays(9);
		await RequireSuccess(await workflow.Api.PutAsJsonAsync($"/api/employees/{id}/status",
			new { employeeStatusType = 2, remarks = "Resigned", effectiveDate = lastDay }));
		var url = $"/api/employees/{id}/final-settlement";

		var start = (await workflow.Api.GetFromJsonAsync<FinalSettlementDto>(url))!;
		(start.LastDay, start.PayMonth, start.PaidAfterExitMonth).ShouldBe((lastDay, $"{month:yyyy-MM}", false));
		(start.DailyRate, start.LeaveDaysAvailable, start.SuggestedLeaveDays).ShouldBe((1000m, 3m, 3m));

		await workflow.Api.PutAsJsonAsync(url, new SaveFinalSettlementRequest { LeaveDays = 3.5m })
			.ShouldRejectAsync(HRErrorCodes.FinalSettlementLeaveDaysExceeded, HttpStatusCode.BadRequest);
		var saved = await SaveAsync(new SaveFinalSettlementRequest
		{
			LeaveDays = 2.5m, Notice = FinalSettlementNotice.DeductFromPay, NoticeDays = 1m,
			Lines = [new() { Name = "Exam duty", Amount = 700m, IsEarning = true, Reason = "Unpaid duty" }]
		});
		(saved.Current!.LeaveAmount, saved.Current.NoticeAmount, saved.Current.Total).ShouldBe((2500m, 1000m, 2200m));
		saved = await SaveAsync(new SaveFinalSettlementRequest
		{
			ConcurrencyStamp = saved.Current.ConcurrencyStamp, LeaveDays = 3m, Notice = FinalSettlementNotice.DeductFromPay, NoticeDays = 1m,
			Lines = [new() { Name = "Unreturned laptop", Amount = 500m, Reason = "Not returned" }]
		});

		var run = await workflow.CalculateAsync(month);
		var row = await workflow.EmployeeAsync(run.Id, id);
		row.PayrollAdjustments.Where(x => x.IsSystemGenerated).Select(x => (x.Name, x.Amount)).ShouldBe(
			[("Leave Encashment", 3000m), ("Notice Period Recovery", 1000m), ("Unreturned laptop", 500m)], ignoreOrder: true);
		row.PayableDays.ShouldBe(10m);
		row.GrossSalary.ShouldBe(10000m);
		var professionalTax = 13000m - 1500m - row.NetPay;
		professionalTax.ShouldBeInRange(0m, 200m);
		saved = (await workflow.Api.GetFromJsonAsync<FinalSettlementDto>(url))!;
		saved.Payroll!.NetPay.ShouldBe(row.NetPay);
		saved.Payroll.BlockingIssues.ShouldBeEmpty();
		await workflow.ReviewAsync(run.Id, id, month);
		await RequireSuccess(await workflow.LockAsync(run.Id, id, month));

		// The paid settlement is history now, and its leave days cannot be paid twice.
		var paid = (await workflow.Api.GetFromJsonAsync<FinalSettlementDto>(url))!;
		paid.Current.ShouldBeNull();
		paid.Locked.Single().Total.ShouldBe(1500m);
		paid.LeaveDaysAvailable.ShouldBe(0m);
		(paid.PayMonth, paid.PaidAfterExitMonth).ShouldBe(($"{current:yyyy-MM}", true));
		await workflow.Api.PutAsJsonAsync(url, new SaveFinalSettlementRequest { ConcurrencyStamp = saved.Current!.ConcurrencyStamp, LeaveDays = 1m })
			.ShouldRejectAsync(HRErrorCodes.FinalSettlementChanged, HttpStatusCode.Conflict);

		var forgotten = await SaveAsync(new SaveFinalSettlementRequest
		{ Lines = [new() { Name = "Travel claim", Amount = 15000m, IsEarning = true, Reason = "Claim received late" }] });
		forgotten.Current!.PayMonth.ShouldBe($"{current:yyyy-MM}");
		var later = await workflow.CalculateAsync(current);
		var laterRow = await workflow.EmployeeAsync(later.Id, id);
		(laterRow.PayableDays, laterRow.GrossSalary, laterRow.TotalDeduction, laterRow.NetPay).ShouldBe((0m, 0m, 0m, 15000m));
		await workflow.ReviewAsync(later.Id, id, current);
		await RequireSuccess(await workflow.LockAsync(later.Id, id, current));
		var slip = (await workflow.Api.GetFromJsonAsync<SalarySlipResponse>(
			$"/api/payroll/salary-slips?employeeId={id}&monthYear={current:yyyy-MM}"))!;
		slip.NetPay.ShouldBe(15000m);

		(await workflow.Api.GetFromJsonAsync<FinalSettlementDto>(url))!.Locked.Count.ShouldBe(2);

		async Task<FinalSettlementDto> SaveAsync(SaveFinalSettlementRequest request)
		{
			using var response = await workflow.Api.PutAsJsonAsync(url, request);
			await RequireSuccess(response);
			return (await response.Content.ReadFromJsonAsync<FinalSettlementDto>())!;
		}
	}

	private static async Task<AcademicYear> YearAsync(ShikshaMitraApiTestFactory factory, DateTime month)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Tenant);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		return (await scope.ServiceProvider.GetRequiredService<IAcademicYearRepository>().GetListAsync())
			.Single(x => x.StartDate <= month && x.EndDate >= month);
	}
}
