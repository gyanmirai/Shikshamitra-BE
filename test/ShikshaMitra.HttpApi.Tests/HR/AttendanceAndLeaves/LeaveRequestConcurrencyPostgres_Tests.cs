using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
public class LeaveRequestConcurrencyPostgres_Tests
{
	[PayrollPostgresFact]
	public async Task Leave_writers_validate_committed_overlap_balance_and_reviewed_assignment()
	{
		using var factory = new PayrollPostgresTestFactory();
		await new Scenario(factory).RunAsync();
	}

	private sealed class Scenario(PayrollPostgresTestFactory factory) : ShikshaMitraApiTestBase(factory)
	{
		private const string Leaves = "/api/leave-management";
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
			var assignment = await AssignAsync(employee.Id, proposal);
			var firstDay = Enumerable.Range(0, 7).Select(i => start.AddDays(i)).First(x => x.DayOfWeek == DayOfWeek.Monday);
			// The seeded academic year can be historical. A verified administrator can record backdated leave.
			using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
			// Exercise both first-use notification setup and the warm path with existing defaults.
			var first = await SubmitOnceAsync(admin, employee.Id, firstDay);
			var second = await SubmitOnceAsync(admin, employee.Id, firstDay.AddDays(1));
			var url = $"{Leaves}/balances?academicYearId={YearId}&employeeId={employee.Id}";
			using var manager = await VerifyScopeAsync(employee.Id, url, services, admin);
			var (approved, competing) = await RaceAsync("UPDATE \"AppEmployeeLeaves\"",
				() => ApproveAsync(manager, first.Id), () => ApproveAsync(admin, second.Id));
			approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
			await ExpectErrorAsync(competing, HRErrorCodes.LeaveInsufficientBalance);

			var balance = (await manager.GetFromJsonAsync<LeaveBalanceListDto>(url, JsonOptions))!
				.Items.Single(x => x.LeavePolicyId == policy.Id && x.PaidType == "Paid");
			balance.UsedDays.ShouldBe(1m);
			balance.PendingDays.ShouldBe(1m);
			balance.RemainingDays.ShouldBe(0m);
			await VerifyProposalAsync(proposal, assignment, start);
			await VerifyEarlyReturnRaceAsync(admin, employee.Id, firstDay.AddDays(7), services);
		}

		private async Task<LeaveRequestCreatedResponse> SubmitOnceAsync(HttpClient admin, Guid employeeId, DateTime day)
		{
			var (created, duplicate) = await RaceAsync("INSERT INTO \"AppEmployeeLeaves\"",
				() => SubmitAsync(admin, employeeId, day),
				() => SubmitAsync(admin, employeeId, day, "T13:00:00"));
			var saved = await ReadCreatedAsync(created);
			await ExpectErrorAsync(duplicate, HRErrorCodes.LeaveOverlap);
			return saved;
		}

		private async Task VerifyEarlyReturnRaceAsync(HttpClient admin, Guid employeeId, DateTime monday, IServiceProvider services)
		{
			using var second = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
			var created = await ReadCreatedAsync(await SubmitAsync(admin, employeeId, monday, paidType: "Unpaid", days: 5));
			using var approved = await ApproveAsync(admin, created.Id);
			approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());

			var input = new LeaveEndEarlyRequestDto { ReturnDate = DateOnly.FromDateTime(monday.AddDays(2)), Reason = "Returned to work" };
			var (ended, late) = await RaceAsync("INSERT INTO \"AppEmployeeLeaveEarlyReturns\"",
				() => admin.PatchAsJsonAsync($"{Leaves}/{created.Id}/end-early", input, JsonOptions),
				() => second.PatchAsJsonAsync($"{Leaves}/{created.Id}/end-early", input, JsonOptions));
			ended.StatusCode.ShouldBe(HttpStatusCode.OK, await ended.Content.ReadAsStringAsync());
			await ExpectErrorAsync(late, HRErrorCodes.LeaveEarlyReturnDateInvalid);

			var records = await services.GetRequiredService<IRepository<EmployeeLeaveEarlyReturn, Guid>>()
				.GetListAsync(x => x.EmployeeLeaveId == created.Id);
			records.ShouldHaveSingleItem().RestoredUnits.ShouldBe(3m);
		}

		private async Task<HttpClient> VerifyScopeAsync(Guid employeeId, string url, IServiceProvider services, HttpClient admin)
		{
			var before = await admin.GetStringAsync(url);
			using var otherTenant = await Factory.CreateOtherSchoolAdminAsync();
			using var foreign = await otherTenant.GetAsync(url);
			await foreign.ShouldDenyWithoutDataAsync("remainingDays");
			(await admin.GetStringAsync(url)).ShouldBe(before);

			var manager = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LeaveManager");
			var actor = CreateClientAs(manager.UserId!.Value);
			actor.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
			using var denied = await actor.GetAsync(url);
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await denied.Content.ReadAsStringAsync());

			var staff = services.GetRequiredService<IEmployeeRepository>();
			var report = await staff.GetAsync(employeeId);
			report.AssignReportingManager(manager.Id);
			await staff.UpdateAsync(report, autoSave: true);
			using var allowed = await actor.GetAsync(url);
			allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());
			return actor;
		}

		private async Task VerifyProposalAsync(
			CreateUpdateHrPolicyAssignmentDto proposal, HrPolicyAssignmentDto assignment, DateTime start)
		{
			var url = $"{Assignments}/{assignment.Id}";
			var replacement = await CreatePolicyAsync(start, 2);
			proposal.ConfirmationToken = await PreviewAsync("update", proposal, assignment.Id);
			proposal.LeavePolicyId = replacement.Id;
			using var changed = await Client.PutAsJsonAsync(url, proposal, JsonOptions);
			await ExpectErrorAsync(changed, HRErrorCodes.HrPolicyImpactConfirmationInvalid);
			(await GetAndReadAsync<HrPolicyAssignmentDto>(url)).LeavePolicyId.ShouldBe(assignment.LeavePolicyId);

			proposal.ConfirmationToken = await PreviewAsync("update", proposal, assignment.Id);
			using var updated = await Client.PutAsJsonAsync(url, proposal, JsonOptions);
			updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
			(await GetAndReadAsync<HrPolicyAssignmentDto>(url)).LeavePolicyId.ShouldBe(replacement.Id);
			using var stale = await Client.PutAsJsonAsync(url, proposal, JsonOptions);
			await ExpectErrorAsync(stale, HRErrorCodes.HrPolicyImpactConfirmationInvalid);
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

		private async Task<HttpResponseMessage> SubmitAsync(HttpClient admin, Guid employeeId, DateTime date, string clock = "",
			string paidType = "Paid", int days = 1)
		{
			using var form = new MultipartFormDataContent();
			form.Add(new StringContent(employeeId.ToString()), "forEmployeeId");
			form.Add(new StringContent(paidType), "paidType");
			form.Add(new StringContent(date.ToString("yyyy-MM-dd") + clock), "startDate");
			form.Add(new StringContent(date.AddDays(days - 1).ToString("yyyy-MM-dd") + clock), "endDate");
			form.Add(new StringContent("Concurrent leave submission"), "reason");
			return await admin.PostAsync($"{Leaves}?academicYearId={YearId}", form);
		}

		private Task<HttpResponseMessage> ApproveAsync(HttpClient client, Guid id) =>
			client.PatchAsJsonAsync($"{Leaves}/{id}/approve", new LeaveApprovalRequestDto { Remarks = "Reviewed" }, JsonOptions);

		private async Task<LeaveRequestCreatedResponse> ReadCreatedAsync(HttpResponseMessage response)
		{
			response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<LeaveRequestCreatedResponse>(JsonOptions))!;
		}

		private static async Task ExpectErrorAsync(HttpResponseMessage response, string error)
		{
			var body = await response.Content.ReadAsStringAsync();
			response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
			body.ShouldContain(error);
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

		private async Task<HrPolicyAssignmentDto> AssignAsync(Guid employeeId, CreateUpdateHrPolicyAssignmentDto proposal)
		{
			var token = await PreviewAsync(HrPolicyAssignmentImpactService.EmployeeOverrideUpsertAction, proposal);
			return await PostAndReadAsync<HrPolicyAssignmentDto>($"{Assignments}/direct-employee-override",
				new UpsertEmployeePolicyOverrideDto
				{
					EmployeeId = employeeId, AcademicYearId = YearId, EffectiveFrom = proposal.EffectiveFrom,
					PayrollPolicyId = proposal.PayrollPolicyId, AttendancePolicyId = proposal.AttendancePolicyId,
					LeavePolicyId = proposal.LeavePolicyId, AssignmentReason = proposal.AssignmentReason,
					ConfirmationToken = token
				});
		}
	}
}
