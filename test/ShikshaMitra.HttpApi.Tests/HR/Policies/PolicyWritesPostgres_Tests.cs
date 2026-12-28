using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.HR.Policies;

[Collection(ApiTestCollection.Name)]
public class PolicyWritesPostgres_Tests
{
	[PayrollPostgresFact]
	public async Task Competing_assignments_and_date_scoped_calendar_changes_preserve_payroll()
	{
		using var factory = new PayrollPostgresTestFactory();
		await new Scenario(factory).RunAsync();
		await new CalendarPayrollImpactApi_Tests(factory).Holiday_edit_preserves_other_months_and_blocks_changes_to_locked_days();
	}

	private sealed class Scenario(PayrollPostgresTestFactory factory) : ShikshaMitraApiTestBase(factory)
	{
		private const string Assignments = "/api/hr/policy-assignments";
		private Guid YearId => Factory.SeededAcademicYearId;

		public async Task RunAsync()
		{
			await EnsureDefaultTestUserHasTenantWideScopeAsync();
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(YearId);
			var start = year.StartDate.Date;
			var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LeaveWriter", dateOfJoining: start);
			await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
			var policy = await CreatePolicyAsync(start, 1);
			var proposal = new CreateUpdateHrPolicyAssignmentDto
			{
				AcademicYearId = YearId, TargetType = "employee", TargetKey = employee.Id.ToString("D"),
				TargetDisplayName = "Leave writer", EffectiveFrom = start, IsActive = true, Priority = 100,
				AttendancePolicyId = (await services.GetRequiredService<IRepository<AttendancePolicy, Guid>>()
					.GetAsync(x => x.AcademicYearId == YearId && x.IsDefault && x.Status == HrPolicyStatus.Active)).Id,
				PayrollPolicyId = (await services.GetRequiredService<IRepository<PayrollPolicy, Guid>>()
					.GetAsync(x => x.AcademicYearId == YearId && x.IsDefault && x.Status == HrPolicyStatus.Active)).Id,
				LeavePolicyId = policy.Id, AssignmentReason = "Concurrency fixture"
			};
			proposal.ConfirmationToken = await PreviewAsync("create", proposal);
			Task<HttpResponseMessage> SaveAsync() => Client.PostAsJsonAsync(Assignments, proposal, JsonOptions);
			var (first, second) = await RaceAsync("INSERT INTO \"HR_PolicyAssignments\"", SaveAsync, SaveAsync);
			using (first)
			using (second)
			{
				first.IsSuccessStatusCode.ShouldBeTrue(await first.Content.ReadAsStringAsync());
				second.IsSuccessStatusCode.ShouldBeFalse();
				(await second.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.HrPolicyAssignmentOverlap);
				var assignment = (await first.Content.ReadFromJsonAsync<HrPolicyAssignmentDto>(JsonOptions))!;
				await services.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>().InsertAsync(
					new PayrollRunItemSnapshot(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId),
						start.ToString("yyyy-MM"), employee.Id) { IsLocked = true }, autoSave: true);
				proposal.EffectiveFrom = start.AddMonths(2);
				proposal.ConfirmationToken = null;
				var impact = await PostAndReadAsync<HrPolicyImpactPreviewDto>($"{Assignments}/impact-preview",
					new HrPolicyAssignmentImpactPreviewRequestDto { Action = "update", Assignment = proposal, AssignmentId = assignment.Id });
				impact.LockedPayrollMonths.Select(x => x.Label).ShouldContain(start.ToString("yyyy-MM"));
				impact.BlockingWarnings.ShouldContain(x => x.Code == HRErrorCodes.LockedPayrollImpact);
			}
			await CheckOverrideRepairAsync(services, start, proposal);
		}

		private async Task CheckOverrideRepairAsync(IServiceProvider services, DateTime start, CreateUpdateHrPolicyAssignmentDto proposal)
		{
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "OverrideWriter", dateOfJoining: start);
			await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
			proposal.TargetKey = employee.Id.ToString("D");
			var repository = services.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>();
			Task<HrPolicyAssignment> InsertAsync(int from, int to) => repository.InsertAsync(new HrPolicyAssignment(
				Guid.NewGuid(), tenantId, YearId, HrPolicyAssignmentTargetType.Employee, proposal.TargetKey, "Override writer",
				proposal.AttendancePolicyId, proposal.PayrollPolicyId, proposal.LeavePolicyId,
				start.AddMonths(from), start.AddMonths(to).AddDays(-1), true, 100, "Override"), autoSave: true);
			var selected = await InsertAsync(0, 3);
			await InsertAsync(3, 8);
			var lockedMonth = start.AddMonths(6).ToString("yyyy-MM");
			await services.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>().InsertAsync(
				new PayrollRunItemSnapshot(Guid.NewGuid(), tenantId, lockedMonth, employee.Id) { IsLocked = true }, autoSave: true);
			proposal.EffectiveFrom = start;
			proposal.EffectiveTo = start.AddMonths(4).AddDays(-1);
			var impact = await PostAndReadAsync<HrPolicyImpactPreviewDto>($"{Assignments}/impact-preview",
				new HrPolicyAssignmentImpactPreviewRequestDto
				{
					Action = HrPolicyAssignmentImpactService.EmployeeOverrideUpsertAction, Assignment = proposal, AssignmentId = selected.Id
				});
			impact.LockedPayrollMonths.Select(x => x.Label).ShouldContain(lockedMonth);
			impact.BlockingWarnings.ShouldContain(x => x.Code == HRErrorCodes.LockedPayrollImpact);
		}

		private async Task<(HttpResponseMessage First, HttpResponseMessage Second)> RaceAsync(
			string write, Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
		{
			var barrier = factory.Barrier;
			barrier.Arm(write);
			var firstTask = first();
			Task<HttpResponseMessage> secondTask;
			try
			{
				await AwaitBarrierAsync(firstTask, barrier.Reached);
				barrier.Observe("INSERT INTO \"HR_PayrollInputRevisions\"");
				secondTask = second();
				await AwaitBarrierAsync(secondTask, barrier.Observed);
			}
			finally
			{
				barrier.Release();
			}

			return (await firstTask, await secondTask);
		}

		private static async Task AwaitBarrierAsync(Task<HttpResponseMessage> response, Task barrier)
		{
			if (await Task.WhenAny(response, barrier).WaitAsync(TimeSpan.FromSeconds(20)) == response)
				throw new InvalidOperationException($"Request exited before the database barrier: {await (await response).Content.ReadAsStringAsync()}");
		}

		private Task<LeavePolicyResponse> CreatePolicyAsync(DateTime start, int days) =>
			PostAndReadAsync<LeavePolicyResponse>($"/api/leave-policies?academicYearId={YearId}", new LeavePolicyCreateRequest
			{
				PolicyTitle = $"Leave concurrency {days}", Status = "Active", EffectiveFrom = start,
				Rules =
				[
					new() { PaidType = "Paid", EntitlementMode = "Limited", AccrualPolicyType = "Yearly", LeaveCount = days, RequiresApproval = true },
					new() { PaidType = "Unpaid", EntitlementMode = "Unlimited", AccrualPolicyType = "Yearly", RequiresApproval = true, AllowNegativeBalance = true }
				]
			});

		private async Task<string> PreviewAsync(string action, CreateUpdateHrPolicyAssignmentDto proposal, Guid? id = null)
		{
			var preview = await PostAndReadAsync<HrPolicyImpactPreviewDto>($"{Assignments}/impact-preview",
				new HrPolicyAssignmentImpactPreviewRequestDto { Action = action, Assignment = proposal, AssignmentId = id });
			preview.ConfirmationToken.ShouldNotBeNullOrWhiteSpace();
			return preview.ConfirmationToken;
		}
	}
}
