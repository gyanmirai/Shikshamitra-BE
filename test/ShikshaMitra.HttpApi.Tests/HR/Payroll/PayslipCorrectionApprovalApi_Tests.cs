using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Microsoft.AspNetCore.Hosting;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using PayslipPermission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip;
using PayrollPermission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll;

public sealed class PayslipCorrectionApprovalPostgresFactAttribute : FactAttribute
{
	public PayslipCorrectionApprovalPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYROLL_CORRECTION_APPROVAL_TEST_POSTGRES")))
			Skip = "Set PAYROLL_CORRECTION_APPROVAL_TEST_POSTGRES to a fresh disposable loopback payroll_tests_* database.";
	}
}

public sealed class PayslipCorrectionApprovalPostgresTestFactory : PayslipPostgresTestFactory
{
	protected override string ConnectionVariable => "PAYROLL_CORRECTION_APPROVAL_TEST_POSTGRES";

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.UseNotificationLinks();
	}
}

[Collection(ApiTestCollection.Name)]
[Trait("Database", "PostgreSQL")]
public partial class PayslipCorrectionApprovalApi_Tests
{
	private const string Corrections = "/api/payroll/payslip-corrections";
	private const string ApprovalSettings = "/api/payroll/run/approval-settings";
	private const string ApprovalPaused = "HR:Payroll:030052";
	private const string ApproverRequired = "HR:Payroll:030053";
	private const string IndependentApproverRequired = "HR:Payroll:030054";
	private const string StartedByApprover = "HR:Payroll:030057";
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

	[PayslipCorrectionApprovalPostgresFact]
	public async Task Corrections_follow_the_school_payroll_approval_setting()
	{
		using var factory = new PayslipCorrectionApprovalPostgresTestFactory();
		var workflow = new EsiPayrollWorkflowScenario(factory);
		var hr = workflow.Api;
		var hrId = Guid.Parse(TestAuthHandler.TestUserId);
		var approverId = Guid.NewGuid();
		var replacementId = Guid.NewGuid();
		await AddUsersAsync(factory, hrId, approverId, replacementId);
		using var approver = ApproverClient(factory, approverId);
		using var replacement = ApproverClient(factory, replacementId);

		var month = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var employeeId = await IssuePayslipAsync(factory, workflow, month);
		var issued = await CurrentDocumentAsync(hr, employeeId, month);

		// Corrections need payslip access, so payroll view and lock alone do not make someone the approver.
		using (var payrollOnly = factory.CreateClient())
		{
			payrollOnly.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
				string.Join(',', PayrollPermission.ManageWorkflow, PayrollPermission.View, PayrollPermission.Lock));
			using var refused = await payrollOnly.PutAsJsonAsync(ApprovalSettings,
				new ConfigurePayrollApprovalCommand { ApproverId = approverId, Reason = "Independent approver" }, Json);
			refused.IsSuccessStatusCode.ShouldBeFalse();
			(await refused.Content.ReadAsStringAsync()).ShouldContain("PAYROLL_APPROVER_PERMISSION_REQUIRED");
			(await payrollOnly.GetFromJsonAsync<List<PayrollApproverDto>>($"{ApprovalSettings}/approvers", Json))!.ShouldBeEmpty();
		}

		var version = (await SendAsync<PayrollApprovalSettingsDto>(hr, HttpMethod.Put, ApprovalSettings,
			new ConfigurePayrollApprovalCommand { ApproverId = approverId, Reason = "Independent approver" })).Version;
		version = await ChangeModeAsync(hr, "activate", version);

		// The preparer holds every payroll permission but is not the school's approver.
		await using var notices = await factory.UseHrNotificationsAsync();
		var reviewed = await PrepareAsync(hr, issued.Id);
		await factory.DeliverHrNotificationsAsync();
		var request = (await factory.ReadHrInboxAsync(reviewed.Id)).ShouldHaveSingleItem();
		request.EventKey.ShouldBe(HrNotificationEventKeys.PayslipCorrectionApprovalRequested);
		request.UserId.ShouldBe(approverId);
		request.Link.ShouldEndWith($"/hr/payroll/payslip-generation?month={month:yyyy-MM}&employee={employeeId:D}");
		await hr.PostAsJsonAsync(ApplyUrl(reviewed), Action(reviewed), Json).ShouldRejectAsync(ApproverRequired, HttpStatusCode.Forbidden);
		(await CurrentDocumentAsync(hr, employeeId, month)).Id.ShouldBe(issued.Id);
		var preparerView = await ApprovalAsync(hr, issued.Id, reviewed.Id);
		preparerView.GetProperty("required").GetBoolean().ShouldBeTrue();
		preparerView.GetProperty("canComplete").GetBoolean().ShouldBeFalse();
		preparerView.GetProperty("blockedCode").GetString().ShouldBe(ApproverRequired);
		preparerView.GetProperty("approverName").GetString().ShouldBe("correction-approver-1");

		// Lock permission alone is not enough for anyone else, and a paused workflow stops everyone.
		await replacement.PostAsJsonAsync(ApplyUrl(reviewed), Action(reviewed), Json).ShouldRejectAsync(ApproverRequired, HttpStatusCode.Forbidden);
		using (var otherSchool = await factory.CreateOtherSchoolAdminAsync())
			await otherSchool.PostAsJsonAsync(ApplyUrl(reviewed), Action(reviewed), Json).ShouldDenyWithoutDataAsync("concurrencyStamp");
		using (var host = factory.CreateClient())
		{
			host.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, "host");
			await host.PostAsJsonAsync(ApplyUrl(reviewed), Action(reviewed), Json).ShouldDenyWithoutDataAsync("concurrencyStamp");
		}
		version = await ChangeModeAsync(hr, "pause", version);
		await approver.PostAsJsonAsync(ApplyUrl(reviewed), Action(reviewed), Json).ShouldRejectAsync(ApprovalPaused, HttpStatusCode.Conflict);
		await hr.PostAsJsonAsync(ApplyUrl(reviewed), Action(reviewed), Json).ShouldRejectAsync(ApprovalPaused, HttpStatusCode.Conflict);
		version = await ChangeModeAsync(hr, "resume", version);

		// Changing the approver takes effect for corrections that are already reviewed.
		version = await ConfigureAsync(hr, replacementId, false, version);
		await approver.PostAsJsonAsync(ApplyUrl(reviewed), Action(reviewed), Json).ShouldRejectAsync(ApproverRequired, HttpStatusCode.Forbidden);
		version = await ConfigureAsync(hr, approverId, false, version);

		(await ApprovalAsync(approver, issued.Id, reviewed.Id)).GetProperty("canComplete").GetBoolean().ShouldBeTrue();
		var applied = await SendAsync<PayslipCorrectionDto>(approver, HttpMethod.Post, ApplyUrl(reviewed), Action(reviewed));
		applied.Status.ShouldBe("APPLIED");
		(await SendAsync<PayslipCorrectionDto>(approver, HttpMethod.Post, ApplyUrl(reviewed), Action(reviewed)))
			.ResultDocumentId.ShouldBe(applied.ResultDocumentId);
		var reissued = await CurrentDocumentAsync(hr, employeeId, month);
		var correctedNotice = (await factory.ReadHrCapturesAsync(reissued.Id)).ShouldHaveSingleItem();
		correctedNotice.EventKey.ShouldBe(HrNotificationEventKeys.PayslipCorrected);
		correctedNotice.ActorId.ShouldBe(approverId);
		reissued.Id.ShouldBe(applied.ResultDocumentId!.Value);
		await WithDatabaseAsync(factory, async db =>
		{
			var audit = await db.Set<HrAuditEvent>().SingleAsync(x => x.EntityType == "payslip_correction" && x.EntityId == reviewed.Id);
			audit.ActorUserId.ShouldBe(approverId);
			audit.ContextJson!.ShouldContain(hrId.ToString());
			// The email must still go out when the approver cannot generate payslips.
			(await db.Set<PayslipDelivery>().SingleAsync(x => x.DocumentId == applied.ResultDocumentId))
				.RequiredPermission.ShouldBe(PayrollPermission.Lock);
		});

		// An approver who prepared any part of the correction is no longer independent.
		using var fullApprover = factory.CreateClient();
		fullApprover.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, approverId.ToString());
		var draft = await StartAsync(hr, reissued.Id);
		var calculated = await CalculateAsync(fullApprover, draft);
		calculated.Approval.ShouldNotBeNull().Required.ShouldBeTrue();
		calculated.Approval.CanComplete.ShouldBeFalse();
		var mixed = await ReviewAsync(hr, calculated);
		await approver.PostAsJsonAsync(ApplyUrl(mixed), Action(mixed), Json).ShouldRejectAsync(IndependentApproverRequired, HttpStatusCode.Forbidden);
		(await factory.ReadHrCapturesAsync(mixed.Id)).ShouldBeEmpty();

		// Recalculating cannot help the approver who started a correction, so they are told to cancel it.
		await SendAsync<PayslipCorrectionDto>(hr, HttpMethod.Post, $"{Corrections}/{mixed.Id}/cancel", Action(mixed));
		// Organization assignments advance the school input revision. Complete routing setup before calculation.
		var roleId = Guid.NewGuid();
		var sections = await AssignTwoSectionsAsync(factory, roleId, employeeId);
		var started = await StartAsync(fullApprover, reissued.Id);
		mixed = await ReviewAsync(hr, await CalculateAsync(hr, started));
		await approver.PostAsJsonAsync(ApplyUrl(mixed), Action(mixed), Json).ShouldRejectAsync(StartedByApprover, HttpStatusCode.Forbidden);

		version = await AssertCombinedWorkflowAsync(factory, hr, approver, replacement, approverId, replacementId,
			employeeId, reissued.Id, mixed, version, roleId, sections);

		// Self-finalization is an explicit school choice and still needs the preparation permissions.
		version = await ConfigureAsync(hr, approverId, true, version);
		await replacement.PostAsJsonAsync(ApplyUrl(mixed), Action(mixed), Json).ShouldRejectAsync(ApproverRequired, HttpStatusCode.Forbidden);
		(await SendAsync<PayslipCorrectionDto>(hr, HttpMethod.Post, ApplyUrl(mixed), Action(mixed))).Status.ShouldBe("APPLIED");
		await ConfigureAsync(hr, approverId, false, version);

		await PaidSettlementNeedsTheApproverAsync(workflow, approver, employeeId, month);
	}

	private static async Task PaidSettlementNeedsTheApproverAsync(EsiPayrollWorkflowScenario workflow, HttpClient approver,
		Guid employeeId, DateTime month)
	{
		var hr = workflow.Api;
		var paid = await CurrentDocumentAsync(hr, employeeId, month);
		await EsiPayrollWorkflowScenario.RequireSuccess(await hr.PostAsJsonAsync("/api/payroll/payslip-documents/payment", new RecordPayslipPaymentDto
		{ DocumentId = paid.Id, IdempotencyKey = Guid.NewGuid(), PaidAt = DateTimeOffset.UtcNow.AddMinutes(-1), Reference = "Synthetic payment" }, Json));
		var later = month.AddMonths(1);
		await workflow.SeedAttendanceAsync(employeeId, later);
		var target = await workflow.CalculateAsync(later);
		var reviewed = await PrepareAsync(hr, paid.Id);
		var settle = new SettlePayslipCorrectionDto { ConcurrencyStamp = reviewed.ConcurrencyStamp,
			TargetMonth = later.ToString("yyyy-MM"), PreviewRunId = target.Id };
		var url = $"{Corrections}/{reviewed.Id}/settle";
		await hr.PostAsJsonAsync(url, settle, Json).ShouldRejectAsync(ApproverRequired, HttpStatusCode.Forbidden);
		(await workflow.StatusAsync(target.Id)).Status.ShouldBe("SUCCEEDED");
		(await SendAsync<PayslipCorrectionDto>(approver, HttpMethod.Post, url, settle)).SettlementMonth.ShouldBe(settle.TargetMonth);
		(await SendAsync<PayslipCorrectionDto>(approver, HttpMethod.Post, url, settle)).Status.ShouldBe("APPLIED");
	}

	private static async Task<Guid> IssuePayslipAsync(PayslipCorrectionApprovalPostgresTestFactory factory,
		EsiPayrollWorkflowScenario workflow, DateTime month)
	{
		await PayrollTestHelper.SetSchoolProfileForTestAsync(factory, "Synthetic Approval School", "Synthetic Test Road, Ahmedabad");
		const string settingsUrl = "/api/payroll/payslip-settings";
		var settings = (await workflow.Api.GetFromJsonAsync<PayslipSettingsDto>(settingsUrl, Json))!;
		settings.AutomaticEmail = true;
		settings.IdempotencyKey = Guid.NewGuid();
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.Api.PutAsJsonAsync(settingsUrl, settings, Json));
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(workflow.Api, "CorrectionApproval", dateOfJoining: month);
		await workflow.ConfigureAsync(true);
		await workflow.EnrollAsync(employee.Id, "1234567890");
		await workflow.SaveCompensationAsync(employee.Id, month, "GROSS", 15000m);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.ActivateAsync(employee.Id));
		await workflow.SeedAttendanceAsync(employee.Id, month);
		var run = await workflow.CalculateAsync(month);
		await workflow.ReviewAsync(run.Id, employee.Id, month);
		var academicYearId = Guid.Empty;
		await WithDatabaseAsync(factory, async db => academicYearId = await db.Set<AcademicYear>()
			.Where(x => x.StartDate <= month && x.EndDate >= month).Select(x => x.Id).SingleAsync());
		using var locked = await workflow.Api.PostAsJsonAsync("/api/payroll/run", new
		{
			month = month.ToString("yyyy-MM"), previewRunId = run.Id, employeeIds = new[] { employee.Id },
			bankAccountId = await PayrollTestHelper.CreatePayrollBankAsync(workflow.Api, academicYearId)
		});
		await EsiPayrollWorkflowScenario.RequireSuccess(locked);
		return employee.Id;
	}

	private static async Task<PayslipCorrectionDto> PrepareAsync(HttpClient client, Guid documentId) =>
		await ReviewAsync(client, await CalculateAsync(client, await StartAsync(client, documentId)));

	private static Task<PayslipCorrectionDto> StartAsync(HttpClient client, Guid documentId) =>
		SendAsync<PayslipCorrectionDto>(client, HttpMethod.Post, Corrections, new StartPayslipCorrectionDto
		{ DocumentId = documentId, IdempotencyKey = Guid.NewGuid(), Reason = "Correct a synthetic absence" });

	private static Task<PayslipCorrectionDto> CalculateAsync(HttpClient client, PayslipCorrectionDto draft)
	{
		draft.Attendance.First(x => x.Status == EmployeeAttendanceStatusType.Present && x.Date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
			.Status = EmployeeAttendanceStatusType.FullDayLeave;
		return SendAsync<PayslipCorrectionDto>(client, HttpMethod.Post, $"{Corrections}/{draft.Id}/calculate",
			new CalculatePayslipCorrectionDto { ConcurrencyStamp = draft.ConcurrencyStamp, Attendance = draft.Attendance });
	}

	private static Task<PayslipCorrectionDto> ReviewAsync(HttpClient client, PayslipCorrectionDto calculated) =>
		SendAsync<PayslipCorrectionDto>(client, HttpMethod.Post, $"{Corrections}/{calculated.Id}/review", Action(calculated));

	private static async Task<PayslipDocumentDto> CurrentDocumentAsync(HttpClient client, Guid employeeId, DateTime month) =>
		(await client.GetFromJsonAsync<List<PayslipDocumentDto>>(
			$"/api/payroll/payslip-documents?employeeId={employeeId}&monthYear={month:yyyy-MM}", Json))!.Single(x => x.IsCurrent);

	private static async Task<JsonElement> ApprovalAsync(HttpClient client, Guid documentId, Guid correctionId) =>
		(await client.GetFromJsonAsync<JsonElement>($"{Corrections}?documentId={documentId}", Json)).EnumerateArray()
			.Single(x => x.GetProperty("id").GetGuid() == correctionId).GetProperty("approval");

	private static async Task<int> ConfigureAsync(HttpClient client, Guid approverId, bool selfFinalize, int version) =>
		(await SendAsync<PayrollApprovalSettingsDto>(client, HttpMethod.Put, ApprovalSettings, new ConfigurePayrollApprovalCommand
		{ ApproverId = approverId, AllowSelfFinalization = selfFinalize, ExpectedVersion = version, Reason = "Synthetic change" })).Version;

	private static async Task<int> ChangeModeAsync(HttpClient client, string action, int version) =>
		(await SendAsync<PayrollApprovalSettingsDto>(client, HttpMethod.Post, $"{ApprovalSettings}/{action}",
			new PayrollApprovalSettingsCommand { ExpectedVersion = version, Reason = "Synthetic change" })).Version;

	private static string ApplyUrl(PayslipCorrectionDto correction) => $"{Corrections}/{correction.Id}/apply";
	private static PayslipCorrectionActionDto Action(PayslipCorrectionDto correction) => new() { ConcurrencyStamp = correction.ConcurrencyStamp };

	private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object body)
	{
		using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body, body.GetType(), options: Json) };
		using var response = await client.SendAsync(request);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		return (await response.Content.ReadFromJsonAsync<T>(Json))!;
	}

	private static HttpClient ApproverClient(PayslipCorrectionApprovalPostgresTestFactory factory, Guid userId)
	{
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, userId.ToString());
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			string.Join(',', PayslipPermission.View, PayrollPermission.View, PayrollPermission.Lock));
		return client;
	}

	private static Task AddUsersAsync(PayslipCorrectionApprovalPostgresTestFactory factory, Guid hrId, params Guid[] approvers) =>
		WithDatabaseAsync(factory, async db =>
		{
			var tenantId = EsiPayrollWorkflowScenario.Tenant;
			if (!await db.Set<IdentityUser>().AnyAsync(x => x.Id == hrId))
				db.Add(new IdentityUser(hrId, "correction-preparer", "correction-preparer@example.invalid", tenantId));
			for (var index = 0; index < approvers.Length; index++)
			{
				var name = $"correction-approver-{index + 1}";
				db.Add(new IdentityUser(approvers[index], name, $"{name}@example.invalid", tenantId));
				db.Add(new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: approvers[index]));
			}
		});

	private static async Task WithDatabaseAsync(PayslipCorrectionApprovalPostgresTestFactory factory, Func<ShikshaMitraDbContext, Task> action)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(EsiPayrollWorkflowScenario.Tenant);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync());
		await unit.CompleteAsync();
	}
}
