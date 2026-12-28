using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Settings;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public sealed class RehirePayrollPostgresFactAttribute : FactAttribute
{
	public RehirePayrollPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYROLL_REHIRE_TEST_POSTGRES")))
			Skip = "Set PAYROLL_REHIRE_TEST_POSTGRES to a fresh disposable loopback payroll_tests_* database.";
	}
}

public sealed class RehirePayrollPostgresTestFactory : PayslipPostgresTestFactory
{
	protected override string ConnectionVariable => "PAYROLL_REHIRE_TEST_POSTGRES";
}

[Collection(ApiTestCollection.Name)]
public partial class RehirePayrollApi_Tests
{
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

	[RehirePayrollPostgresFact]
	public async Task Rehire_payroll_waits_until_the_earlier_payslip_stops_at_the_corrected_last_day()
	{
		using var factory = new RehirePayrollPostgresTestFactory();
		var workflow = new EsiPayrollWorkflowScenario(factory);
		var today = EmployeeTestHelper.SchoolToday;
		var month = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-1);
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		await PayrollTestHelper.SetSchoolProfileForTestAsync(factory, "Synthetic Rehire School", "Synthetic Test Road, Ahmedabad");
		await workflow.ConfigureAsync(true);

		await PayOnceAcrossRehireAsync(factory, workflow, month, savedEvidence: false);
		await PayOnceAcrossRehireAsync(factory, workflow, month, savedEvidence: true);
		await ExitBeforeThePaidMonthLeavesNoPayAsync(factory, workflow, month, savedEvidence: false);
		await ExitBeforeThePaidMonthLeavesNoPayAsync(factory, workflow, month, savedEvidence: true);
	}

	private static async Task ExitBeforeThePaidMonthLeavesNoPayAsync(RehirePayrollPostgresTestFactory factory,
		EsiPayrollWorkflowScenario workflow, DateTime month, bool savedEvidence)
	{
		var request = EmployeeTestHelper.BuildPersonalInfoRequest(savedEvidence ? "LateExitEvidence" : "LateExit");
		request.RoleId = factory.SeededRoleId;
		request.InitialWorkShiftAssignment!.WorkShiftId = factory.SeededShiftId;
		var input = JsonSerializer.SerializeToNode(request, Json)!.AsObject();
		input["doj"] = month.AddMonths(-1);
		var employee = await HireAsync(workflow, input);
		await PreparePayAsync(workflow, employee, month);
		if (savedEvidence) await SavePunchesAsync(factory, workflow, employee, month);
		await LockAsync(workflow, employee, month);
		var paid = await DocumentsAsync(workflow, employee, month);
		var lastDay = DateOnly.FromDateTime(month).AddDays(-3);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.Api.PutAsJsonAsync($"/api/employees/{employee}/status",
			new { employeeStatusType = 2, remarks = "Exit recorded late", effectiveDate = lastDay }, Json));

		var corrected = await CorrectAsync(workflow, paid.Single(), savedEvidence);

		corrected.Candidate!.PayableDays.ShouldBe(0m);
		corrected.Candidate.GrossSalary.ShouldBe(0m);
		corrected.Candidate.NetPay.ShouldBe(0m);
		corrected.Candidate.LastEmploymentDay.ShouldBe(lastDay);
	}

	/// <param name="savedEvidence">Whether the issued payslip kept its own attendance evidence, which a correction then replays.</param>
	private static async Task PayOnceAcrossRehireAsync(RehirePayrollPostgresTestFactory factory,
		EsiPayrollWorkflowScenario workflow, DateTime month, bool savedEvidence)
	{
		var request = EmployeeTestHelper.BuildPersonalInfoRequest(savedEvidence ? "RehireEvidence" : "RehirePay");
		request.RoleId = factory.SeededRoleId;
		request.InitialWorkShiftAssignment!.WorkShiftId = factory.SeededShiftId;
		var input = JsonSerializer.SerializeToNode(request, Json)!.AsObject();
		input["doj"] = month;
		var former = await HireAsync(workflow, input);
		await PreparePayAsync(workflow, former, month);
		if (savedEvidence) await SavePunchesAsync(factory, workflow, former, month);
		await LockAsync(workflow, former, month);
		var paidInFull = await DocumentsAsync(workflow, former, month);

		var lastDay = DateOnly.FromDateTime(month).AddDays(9);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.Api.PutAsJsonAsync($"/api/employees/{former}/status",
			new { employeeStatusType = 2, remarks = "Contract ended", effectiveDate = lastDay }, Json));
		input["previousEmploymentId"] = former;
		input["doj"] = month.AddDays(14);
		var returned = await HireAsync(workflow, input);
		await PreparePayAsync(workflow, returned, month);

		var blocked = await workflow.CalculateAsync(month);
		await workflow.ReviewAsync(blocked.Id, returned, month);
		await workflow.LockAsync(blocked.Id, returned, month)
			.ShouldRejectAsync(HRErrorCodes.PayrollBlockingIssuesBeforeLock, HttpStatusCode.BadRequest);
		(await workflow.EmployeeAsync(blocked.Id, returned)).IssueCodes.ShouldContain("PREVIOUS_EMPLOYMENT_PAY_OVERLAP");

		var corrected = await CorrectAsync(workflow, paidInFull.Single(), savedEvidence);
		corrected.Candidate!.PayableDays.ShouldBe(await WorkingDaysAsync(factory, former, month, month.AddDays(9)));
		corrected.Candidate.PayableDays.ShouldBeGreaterThan(0m);
		corrected.Candidate.LastEmploymentDay.ShouldBe(lastDay);
		(await workflow.StatusAsync(blocked.Id)).IsCurrent.ShouldBeFalse();

		var ready = await workflow.CalculateAsync(month);
		var row = await workflow.EmployeeAsync(ready.Id, returned);
		row.PayableDays.ShouldBe(await WorkingDaysAsync(factory, returned, month.AddDays(14), month.AddMonths(1).AddDays(-1)));
		row.IssueCodes.ShouldNotContain("PREVIOUS_EMPLOYMENT_PAY_OVERLAP");
		// PF and professional tax may each apply a monthly limit to both records.
		row.IssueCodes.ShouldContain("SAME_MONTH_REHIRE_REVIEW");
		await workflow.ReviewAsync(ready.Id, returned, month);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.LockAsync(ready.Id, returned, month));
	}

	private static async Task<decimal> WorkingDaysAsync(RehirePayrollPostgresTestFactory factory, Guid employee, DateTime start, DateTime end)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		return await services.GetRequiredService<LeaveWorkCalendarUnitService>().CalculateUnitsAsync(employee, start, end, false);
	}

	private static async Task<Guid> HireAsync(EsiPayrollWorkflowScenario workflow, JsonObject input)
	{
		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(input.ToJsonString()), "data");
		using var response = await workflow.Api.PostAsync("/api/employees/personal-info", form);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		return (await response.Content.ReadFromJsonAsync<PersonalInfoResponse>(Json))!.Id;
	}

	private static async Task PreparePayAsync(EsiPayrollWorkflowScenario workflow, Guid employee, DateTime month)
	{
		await workflow.EnrollAsync(employee, "1234567890");
		await workflow.SaveCompensationAsync(employee, month, "GROSS", 15000m);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.ActivateAsync(employee));
		await workflow.SeedAttendanceAsync(employee, month);
	}

	private static async Task SavePunchesAsync(RehirePayrollPostgresTestFactory factory, EsiPayrollWorkflowScenario workflow,
		Guid employee, DateTime month)
	{
		using (var scope = factory.Services.CreateScope())
		{
			await scope.ServiceProvider.GetRequiredService<ISettingManager>().SetForTenantAsync(
				Guid.Parse(TestAuthHandler.TestTenantId), ShikshaMitraSettingDefinitionProvider.HrReportingTimeZone,
				"Asia/Kolkata", forceToSet: true);
		}
		await EmployeeTestHelper.SetWorkShiftForTestAsync(factory, employee, factory.SeededShiftId, DateOnly.FromDateTime(month));
		var monday = Enumerable.Range(0, 7).Select(offset => month.AddDays(offset)).First(x => x.DayOfWeek == DayOfWeek.Monday);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.Api.PostAsJsonAsync("/api/hr/attendance/take-attendance/day/save", new
		{
			attendanceDate = monday.ToString("yyyy-MM-dd"),
			entries = new[] { new { employeeId = employee, statusWire = "PRESENT",
				inPunchEdit = new { operation = "replace", value = "09:00:00" },
				outPunchEdit = new { operation = "replace", value = "17:00:00" } } }
		}, Json));
	}

	private static async Task LockAsync(EsiPayrollWorkflowScenario workflow, Guid employee, DateTime month)
	{
		var run = await workflow.CalculateAsync(month);
		await workflow.ReviewAsync(run.Id, employee, month);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.LockAsync(run.Id, employee, month));
	}

	private static async Task<List<PayslipDocumentDto>> DocumentsAsync(EsiPayrollWorkflowScenario workflow, Guid employee, DateTime month) =>
		(await workflow.Api.GetFromJsonAsync<List<PayslipDocumentDto>>(
			$"/api/payroll/payslip-documents?employeeId={employee}&monthYear={month:yyyy-MM}", Json))!;

	private static async Task<PayslipCorrectionDto> CorrectAsync(EsiPayrollWorkflowScenario workflow,
		PayslipDocumentDto document, bool savedEvidence)
	{
		var draft = await PostAsync("/api/payroll/payslip-corrections", new StartPayslipCorrectionDto
		{ DocumentId = document.Id, IdempotencyKey = Guid.NewGuid(), Reason = "Stop pay at the last working day" });
		// The recorded last day removes the later days, so no attendance is edited.
		draft.AttendanceEvidenceVersion.HasValue.ShouldBe(savedEvidence);
		draft = await PostAsync($"/api/payroll/payslip-corrections/{draft.Id}/calculate", savedEvidence
			? new
			{
				concurrencyStamp = draft.ConcurrencyStamp,
				attendanceEdits = draft.Attendance.Where(x => x.RequiresExplicitPunchEdit || x.HasApprovedHalfDay).Select(x => new
				{
					date = x.Date, status = x.Status, recordPresent = x.RecordPresent != false,
					inPunchEdit = new { operation = "keep" }, outPunchEdit = new { operation = "keep" }
				})
			}
			: new CalculatePayslipCorrectionDto { ConcurrencyStamp = draft.ConcurrencyStamp, Attendance = draft.Attendance });
		foreach (var step in new[] { "review", "apply" })
			draft = await PostAsync($"/api/payroll/payslip-corrections/{draft.Id}/{step}",
				new PayslipCorrectionActionDto { ConcurrencyStamp = draft.ConcurrencyStamp });
		return draft;

		async Task<PayslipCorrectionDto> PostAsync(string url, object body)
		{
			using var response = await workflow.Api.PostAsJsonAsync(url, body, Json);
			await EsiPayrollWorkflowScenario.RequireSuccess(response);
			return (await response.Content.ReadFromJsonAsync<PayslipCorrectionDto>(Json))!;
		}
	}
}
