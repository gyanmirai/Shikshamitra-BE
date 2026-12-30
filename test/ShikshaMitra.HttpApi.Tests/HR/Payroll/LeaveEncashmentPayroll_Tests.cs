using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Volo.Abp.Timing;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using static ShikshaMitra.HR.Payroll.EsiPayrollWorkflowScenario;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
[Trait("Database", "PostgreSQL")]
public class LeaveEncashmentPayroll_Tests
{
	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Year_end_settlement_uses_payroll_month_salary_and_issues_three_days_exactly_once()
	{
		using var factory = new SettlementFactory();
		var workflow = new EsiPayrollWorkflowScenario(factory);
		var api = workflow.Api;
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		await PayrollTestHelper.SetSchoolProfileForTestAsync(factory, "Synthetic Settlement School", "Synthetic Road, Ahmedabad, Gujarat");
		await workflow.ConfigureAsync(false);
		var year = await CurrentYearAsync(factory);
		var month = new DateTime(year.EndDate.Year, year.EndDate.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var gross = DateTime.DaysInMonth(month.Year, month.Month) * 1000m;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(api, "YearEnd", dateOfJoining: year.StartDate);
		await AssignPoliciesAsync(factory, year, employee.Id);
		var now = DateTime.UtcNow;
		var currentMonth = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		await workflow.SaveCompensationAsync(employee.Id, currentMonth, "GROSS", gross);
		await workflow.SaveCompensationAsync(employee.Id, month.AddMonths(1), "GROSS", gross + 5000);
		await RequireSuccess(await workflow.ActivateAsync(employee.Id));
		await workflow.SeedAttendanceAsync(employee.Id, month);

		const string url = "/api/leave-management/year-end-settlements";
		var preview = await api.PostAsJsonAsync($"{url}/preview", new { academicYearId = year.Id });
		await RequireSuccess(preview);
		var run = (await preview.Content.ReadFromJsonAsync<LeaveYearEndSettlementRunDto>())!;
		run.TotalItems.ShouldBe(1);
		var item = run.Items.Single(x => x.EmployeeId == employee.Id);
		item.IssueCodes.ShouldBeEmpty();
		item.EncashedDays.ShouldBe(3m);
		item.PayrollMonth.ShouldBe(month.ToString("yyyy-MM"));
		item.Amount.ShouldBe(3000m);
		factory.SettlementClock.Now.Returns(year.EndDate.Date.AddHours(6));
		using var premature = await api.PostAsJsonAsync($"{url}/{run.Id}/finalize", new { run.ReviewToken });
		premature.IsSuccessStatusCode.ShouldBeFalse();
		(await premature.Content.ReadAsStringAsync()).ShouldContain("HR:Leave:020048");
		factory.SettlementClock.Now.Returns(year.EndDate.Date.AddDays(1).AddHours(6));
		var actor = employee.UserId!.Value;
		using (var scope = factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Tenant);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), Tenant, userId: actor), autoSave: true);
			await unit.CompleteAsync();
		}

		using var caller = factory.CreateClient();
		caller.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, actor.ToString());
		var filtered = await caller.GetFromJsonAsync<LeaveYearEndSettlementRunDto>(
			$"{url}/page?academicYearId={year.Id}&blockedOnly=true");
		filtered!.Items.ShouldBeEmpty();
		filtered.IncludesOwnPayout.ShouldBe(true);
		using var ownPayout = await caller.PostAsJsonAsync($"{url}/{run.Id}/finalize", new { run.ReviewToken });
		ownPayout.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var adjustment = await FinalizeAsync();
		(await FinalizeAsync()).ShouldBe(adjustment);

		var payroll = await workflow.CalculateWithTdsReviewAsync(month, employee.Id);
		var row = await workflow.EmployeeAsync(payroll.Id, employee.Id);
		var posting = row.PayrollAdjustments.Single(x => x.SourceType == PayrollAdjustmentSourceTypes.LeaveYearEndEncashment);
		posting.Id.ShouldBe(adjustment);
		posting.SourceId.ShouldBe(item.Id);
		posting.IsSystemGenerated.ShouldBeTrue();
		row.AdditionalEarnings.ShouldBe(3000);
		await workflow.ReviewAsync(payroll.Id, employee.Id, month);
		await RequireSuccess(await workflow.LockAsync(payroll.Id, employee.Id, month));
		var slip = (await api.GetFromJsonAsync<SalarySlipResponse>(
			$"/api/payroll/salary-slips?employeeId={employee.Id}&monthYear={month:yyyy-MM}"))!;
		slip.GrossSalary.ShouldBe(gross);
		slip.AdditionalEarnings.ShouldBe(3000m);
		slip.NetPay.ShouldBe(gross + 3000 - 200);

		async Task<Guid> FinalizeAsync()
		{
			var response = await api.PostAsJsonAsync($"{url}/{run.Id}/finalize", new { run.ReviewToken });
			await RequireSuccess(response);
			var finalized = (await response.Content.ReadFromJsonAsync<LeaveYearEndSettlementRunDto>())!;
			return finalized.Items.Single(x => x.EmployeeId == employee.Id).PayrollAdjustmentId!.Value;
		}
	}

	private sealed class SettlementFactory : PayrollPostgresTestFactory
	{
		protected override bool SeedPayslipSchoolProfile => true;
		protected override string ConnectionVariable => "PAYROLL_WORKFLOW_TEST_POSTGRES";
		public IClock SettlementClock { get; } = Substitute.For<IClock>();

		protected override void ConfigureTestDatabase(IServiceCollection services)
		{
			base.ConfigureTestDatabase(services);
			SettlementClock.Now.Returns(DateTime.UtcNow);
			services.AddTransient(provider =>
				ActivatorUtilities.CreateInstance<LeaveSettlementReader>(provider, SettlementClock));
			services.AddTransient(provider =>
				ActivatorUtilities.CreateInstance<LeaveYearEndSettlementWorkflow>(provider, SettlementClock));
		}
	}

	private static async Task<AcademicYear> CurrentYearAsync(ShikshaMitraApiTestFactory factory)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Tenant);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var years = await scope.ServiceProvider.GetRequiredService<IAcademicYearRepository>().GetListAsync();
		var today = DateTime.UtcNow.Date;
		await unit.CompleteAsync();
		return years.Single(x => x.StartDate <= today && x.EndDate >= today);
	}

	internal static async Task AssignPoliciesAsync(ShikshaMitraApiTestFactory factory, AcademicYear year, Guid employeeId)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Tenant);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var policyIds = (await services.GetRequiredService<IRepository<LeavePolicy, Guid>>()
			.GetListAsync(x => x.AcademicYearId == year.Id)).Select(x => x.Id).ToArray();
		var rules = services.GetRequiredService<IRepository<LeavePolicyRule, Guid>>();
		var existing = await rules.GetListAsync(x => Enumerable.Contains(policyIds, x.LeavePolicyId) &&
			x.IsActive && x.PaidType == LeavePaidType.Paid && (x.CarryForward || x.Encashable));
		foreach (var rule in existing)
		{
			rule.Update(rule.PaidType, rule.EntitlementMode, rule.AccrualPolicyType, rule.LeaveCount, false, null, false, null,
				rule.RequiresApproval, rule.MinNoticeDays, rule.MaxDaysPerRequest, rule.AllowHalfDay,
				rule.AttachmentRequiredAfterDays, rule.AllowNegativeBalance, rule.IsActive, rule.PayrollCategory);
		}
		await rules.UpdateManyAsync(existing);
		var leave = new LeavePolicy(Guid.NewGuid(), Tenant, year.Id, "Three paid days", year.StartDate, year.EndDate, HrPolicyStatus.Active);
		leave.ReplaceRules([new LeavePolicyRule(Guid.NewGuid(), Tenant, leave.Id, LeavePaidType.Paid,
			LeaveEntitlementMode.Limited, LeaveAccrualPolicyType.Yearly, 3, false, null, true,
			LeaveEncashmentTiming.EndOfYear, true, 0, 3, false, null, false),
			new LeavePolicyRule(Guid.NewGuid(), Tenant, leave.Id, LeavePaidType.Unpaid,
				LeaveEntitlementMode.Unlimited, LeaveAccrualPolicyType.Yearly, null, false, null, false,
				null, true, 0, 30, true, null, true)]);
		await services.GetRequiredService<IRepository<LeavePolicy, Guid>>().InsertAsync(leave);
		var attendance = await services.GetRequiredService<IRepository<AttendancePolicy, Guid>>()
			.GetAsync(x => x.AcademicYearId == year.Id && x.IsDefault && x.Status == HrPolicyStatus.Active);
		var policies = services.GetRequiredService<IRepository<PayrollPolicy, Guid>>();
		var source = await policies.GetAsync(x => x.AcademicYearId == year.Id && x.IsDefault && x.Status == HrPolicyStatus.Active);
		var payroll = await policies.InsertAsync(new PayrollPolicy(Guid.NewGuid(), Tenant, year.Id, source.WorkCalendarPolicyId,
			"Settlement calendar days", HrPolicyStatus.Active, false, DayCalculationType.TotalMonthDays, null, null,
			source.SaturdayWorkPolicy, source.GetHolidayOverrides(), source.GetLockedMonthSettings()));
		await services.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>().InsertAsync(new HrPolicyAssignment(
			Guid.NewGuid(), Tenant, year.Id, HrPolicyAssignmentTargetType.Employee, employeeId.ToString("D"),
			"Settlement employee", attendance.Id, payroll.Id, leave.Id, year.StartDate, null, true, 100, "Synthetic encashment"));
		await unit.CompleteAsync();
	}
}
