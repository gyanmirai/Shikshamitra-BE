using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
public class SalarySlipAvailabilityApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private static readonly Guid Tenant = Guid.Parse(TestAuthHandler.TestTenantId);
	private static readonly Guid Actor = Guid.Parse(TestAuthHandler.TestUserId);
	private const string Month = "2026-10";
	private const string View = "HR.PayrollManagement.GenerateSalarySlip.View";

	[Fact]
	public async Task Availability_for_last_supported_month_keeps_active_staff_eligible()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "LastPayrollMonth");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		using var response = await Client.GetAsync($"/api/payroll/salary-slips/availability?employeeId={employee.Id}&monthYear=9999-12");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var availability = await response.Content.ReadFromJsonAsync<SalarySlipAvailabilityDto>(JsonOptions);
		availability!.Status.ShouldBe("NOT_PREPARED");
		availability.MonthYear.ShouldBe("9999-12");
		availability.CanViewPayslip.ShouldBeFalse();
	}

	[Fact]
	public async Task Employee_statement_without_issuance_returns_unavailable_months_and_empty_totals()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "StatementWithoutIssuance");
		using var reportCommands = new SelectCommandCapture("HR_PayslipDocuments");
		using var response = await Client.PostAsJsonAsync("/api/hr/reports/preview", new HrReportRequestDto
		{
			ReportType = "Employee salary statement",
			DataSource = HrReportDataSources.PayrollStatement,
			Columns = ["month", "netPay", "status"],
			PageSize = 10,
			Filters = new() { EmployeeIds = [employee.Id], FromDate = new(2026, 9, 1), ToDate = new(2026, 10, 1) }
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var report = (await response.Content.ReadFromJsonAsync<HrReportPreviewDto>(JsonOptions))!;
		report.TotalCount.ShouldBe(2);
		report.Rows.Select(row => row["month"]).ShouldBe(new[] { "2026-09", "2026-10" });
		report.Rows.ShouldAllBe(row => row["status"] == "Unavailable" && row["netPay"] == null);
		report.Totals.ShouldBeEmpty();
		reportCommands.Commands.Count.ShouldBe(1);
	}

	[Fact]
	public async Task Unprepared_and_draft_reads_explain_locking_without_creating_or_exposing_a_payslip()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "IssuedBoundary");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var query = $"employeeId={employee.Id}&monthYear={Month}";
		SalarySlipAvailabilityDto? availability;
		using (var roster = new SelectCommandCapture("AppEmployees"))
		{
			availability = await Client.GetFromJsonAsync<SalarySlipAvailabilityDto>($"/api/payroll/salary-slips/availability?{query}", JsonOptions);
			availability!.Status.ShouldBe("NOT_PREPARED");
			// The eligibility scan for a scope fingerprint must not fetch every staff profile.
			roster.Commands.ShouldContain(sql => sql.Contains("StatusLastChangedAt") && !sql.Contains("FirstName"));
		}
		availability.MonthYear.ShouldBe("2026-10");
		availability.CanViewPayslip.ShouldBeFalse();
		await AssertUnavailableAsync(query);
		Guid draftId = Guid.Empty; var invalidDocument = Guid.NewGuid();
		await InTenantAsync(async services =>
		{
			var slips = services.GetRequiredService<ISalarySlipRepository>();
			(await slips.GetByEmployeeAndMonthAsync(employee.Id, Month)).ShouldBeNull();
			var snapshot = new PayrollRunItemSnapshot(Guid.NewGuid(), Tenant, Month, employee.Id) { NetPay = 12345.67m };
			var draft = await services.GetRequiredService<SalarySlipSnapshotWriter>().GenerateOrGetSalarySlipFromSnapshotAsync(
				snapshot, [new("Synthetic Basic", 12345.67m)], [], [], DayCalculationType.TotalMonthDays);
			draftId = draft.Id;
			await services.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>().InsertAsync(snapshot);
			await services.GetRequiredService<IRepository<PayslipDocument, Guid>>().InsertAsync(new(invalidDocument, Tenant,
				draftId, employee.Id, Month, 1, DateTime.UtcNow, Actor, "{}", [1]));
		});
		availability = await Client.GetFromJsonAsync<SalarySlipAvailabilityDto>($"/api/payroll/salary-slips/availability?{query}", JsonOptions);
		availability!.Status.ShouldBe("PENDING");
		availability.CanViewPayslip.ShouldBeFalse();
		var safeJson = JsonSerializer.Serialize(availability);
		safeJson.ShouldNotContain("12345");
		safeJson.ShouldNotContain(draftId.ToString());
		await AssertUnavailableAsync(query);
		await Client.GetAsync($"/api/payroll/payslip-documents/{invalidDocument}/pdf").ShouldRejectAsync(HRErrorCodes.PayslipNotAvailable);
		(await Client.GetFromJsonAsync<System.Collections.Generic.List<PayslipDocumentDto>>($"/api/payroll/payslip-documents?{query}", JsonOptions))!.ShouldBeEmpty();
		var issued = await Client.GetFromJsonAsync<PagedResultDto<IssuedPayslipListItem>>(
			$"/api/payroll/payslip-documents/issued?monthYear={Month}&search=IssuedBoundary", JsonOptions);
		issued!.TotalCount.ShouldBe(0);
		await InTenantAsync(async services =>
		{
			var service = services.GetRequiredService<ISalarySlipAppService>();
			(await Should.ThrowAsync<BusinessException>(() => service.GetAsync(draftId))).Code.ShouldBe(HRErrorCodes.PayslipNotAvailable);
			(await Should.ThrowAsync<BusinessException>(() => service.GenerateSalarySlipAsync(new() { EmployeeId = employee.Id, MonthYear = Month }))).Code.ShouldBe(HRErrorCodes.PayslipNotAvailable);
			(await Should.ThrowAsync<BusinessException>(() => service.UpdateAsync(draftId, new() { Remarks = "Must remain unmodified" }))).Code.ShouldBe(HRErrorCodes.PayslipNotAvailable);
			(await services.GetRequiredService<ISalarySlipRepository>().GetAsync(draftId)).Status.ShouldBe(SalarySlipStatus.Draft);
			(await services.GetRequiredService<ISalarySlipRepository>().GetAsync(draftId)).Remarks.ShouldBeNull();
		});
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Ineligible_employee_month_does_not_advise_preparing_or_locking_payroll(bool prejoining)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var joined = prejoining ? new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc) : new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "UnavailableBoundary", dateOfJoining: joined);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		if (!prejoining)
			await InTenantAsync(async services =>
			{
				var inactive = await services.GetRequiredService<EmployeeManager>().UpdateEmployeeStatusAsync(employee.Id,
					EmployeeStatusType.Inactive, "Synthetic availability lifecycle fixture", new DateOnly(2026, 9, 30));
				await services.GetRequiredService<IEmployeeRepository>().UpdateAsync(inactive, true);
			});
		var availability = await Client.GetFromJsonAsync<SalarySlipAvailabilityDto>($"/api/payroll/salary-slips/availability?employeeId={employee.Id}&monthYear={Month}", JsonOptions);
		availability!.Status.ShouldBe("UNAVAILABLE");
		availability.CanViewPayslip.ShouldBeFalse();
		availability.Message.ShouldNotContain("lock", Case.Insensitive);
		availability.Message.ShouldNotContain("prepare", Case.Insensitive);
	}

	[Theory]
	[InlineData("QUEUED", "PREPARING")]
	[InlineData("RUNNING", "PREPARING")]
	[InlineData("FAILED", "FAILED")]
	[InlineData("SUCCEEDED", "REVIEWED")]
	[InlineData("STALE", "PENDING")]
	[InlineData("SUCCEEDED", "PENDING", true)]
	[InlineData("QUEUED", "NOT_PREPARED", true)]
	[InlineData("RUNNING", "NOT_PREPARED", true)]
	[InlineData("FAILED", "NOT_PREPARED", true)]
	public async Task Availability_tracks_preparation_review_and_staleness_without_starting_a_run(string state, string expected, bool obsolete = false)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "StatusBoundary", dateOfJoining: new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var runId = Guid.NewGuid();
		await InTenantAsync(async services =>
		{
			var scoped = await services.GetRequiredService<PayrollScopedEmployeeResolver>().GetScopedPayrollEmployeesAsync(2026, 10, false);
			var fingerprint = PayrollPreviewRunAppService.ScopeFingerprint(scoped.Select(x => x.Id));
			var run = new PayrollPreviewRun(runId, Tenant, Actor, Month, null, fingerprint, scoped.Count, DateTime.UtcNow);
			if (obsolete) run.ExtraProperties.Remove(PayrollPreviewRun.CalculationVersionProperty);
			if (state != "QUEUED")
			{
				run.Start(state == "STALE" ? Guid.NewGuid() : await services.GetRequiredService<IPayrollInputRevisionStore>().ReadMonthAsync(Month), DateTime.UtcNow);
				if (state == "FAILED") run.Fail(HRErrorCodes.PayrollPreviewFailed, DateTime.UtcNow);
				else if (state != "RUNNING") run.Complete("{}", DateTime.UtcNow);
			}
			await services.GetRequiredService<IRepository<PayrollPreviewRun, Guid>>().InsertAsync(run);
			if (state is "SUCCEEDED" or "STALE")
			{
				var snapshot = new PayrollRunItemSnapshot(Guid.NewGuid(), Tenant, Month, employee.Id);
				snapshot.MarkReviewed(Actor, DateTime.UtcNow);
				await services.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>().InsertAsync(snapshot);
				await services.GetRequiredService<IRepository<PayrollRunReview, Guid>>().InsertAsync(new(Guid.NewGuid(), Tenant, Month,
					employee.Id, Actor, DateTime.UtcNow, runId));
			}
		});
		using var previews = new SelectCommandCapture("HR_PayrollPreviewRuns");
		var availability = await Client.GetFromJsonAsync<SalarySlipAvailabilityDto>($"/api/payroll/salary-slips/availability?employeeId={employee.Id}&monthYear={Month}", JsonOptions);
		availability!.Status.ShouldBe(expected);
		previews.Commands.ShouldContain(sql => sql.Contains("ExtraProperties") && !sql.Contains("SummaryJson"));
		availability.MonthYear.ShouldBe("2026-10");
		availability.CanViewPayslip.ShouldBeFalse();
		await InTenantAsync(async services => (await services.GetRequiredService<IRepository<PayrollPreviewRun, Guid>>().GetAsync(runId)).Status.ShouldBe(state == "STALE" ? "SUCCEEDED" : state));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Issued_finalized_and_paid_slips_return_identical_frozen_documents(bool paid)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "FrozenBoundary");
		var slipId = Guid.Empty; var documentId = Guid.NewGuid();
		byte[] pdf = [37, 80, 68, 70, 45, 49, 46, 55];
		await InTenantAsync(async services =>
		{
			var snapshot = new PayrollRunItemSnapshot(Guid.NewGuid(), Tenant, Month, employee.Id) { NetPay = 10000m };
			var slip = await services.GetRequiredService<SalarySlipSnapshotWriter>().GenerateOrGetSalarySlipFromSnapshotAsync(
				snapshot, [new("Basic", 10000m)], [], [], DayCalculationType.TotalMonthDays);
			slipId = slip.Id;
			slip.FinalizeSlip();
			if (paid) slip.RecordPayment(DateTimeOffset.UtcNow.AddMinutes(-1), "synthetic-payment", Actor, Guid.NewGuid());
			await services.GetRequiredService<ISalarySlipRepository>().UpdateAsync(slip);
			var documents = services.GetRequiredService<IRepository<PayslipDocument, Guid>>();
			var previousId = Guid.NewGuid();
			var issuedAt = DateTime.UtcNow;
			await documents.InsertAsync(new(previousId, Tenant, slipId, employee.Id, Month, 1,
				issuedAt.AddDays(-1), Actor, "{}", pdf));
			var facts = new SalarySlipDto { Id = slipId, EmployeeId = employee.Id, EmployeeName = "Frozen Synthetic Staff",
				DocumentId = documentId, DocumentRevision = 2, MonthYear = Month, NetSalary = 10000m };
			await documents.InsertAsync(new(documentId, Tenant, slipId, employee.Id, Month, 2,
				issuedAt, Actor, JsonSerializer.Serialize(facts), pdf, previousId, "Synthetic correction", Guid.NewGuid()));
		});
		var listPath = $"/api/payroll/payslip-documents/issued?search={Uri.EscapeDataString(employee.FirstName)}&maxResultCount=1";
		var issued = await Client.GetFromJsonAsync<PagedResultDto<IssuedPayslipListItem>>(
			$"{listPath}&monthYear={Month}", JsonOptions);
		issued!.TotalCount.ShouldBe(1);
		var item = issued.Items.ShouldHaveSingleItem();
		item.Id.ShouldBe(documentId);
		item.EmployeeId.ShouldBe(employee.Id);
		item.Revision.ShouldBe(2);
		item.IsPaid.ShouldBe(paid);
		var otherMonth = await Client.GetFromJsonAsync<PagedResultDto<IssuedPayslipListItem>>(
			$"{listPath}&monthYear=2026-09", JsonOptions);
		otherMonth!.TotalCount.ShouldBe(0);
		var reportRequest = new HrReportRequestDto
		{
			ReportType = "Employee salary statement",
			DataSource = HrReportDataSources.PayrollStatement,
			Columns = ["month", "employeeName", "netPay", "status"],
			PageSize = 1,
			Filters = new() { EmployeeIds = [employee.Id], FromDate = new(2026, 9, 1), ToDate = new(2026, 10, 1) }
		};
		using (var reportCommands = new SelectCommandCapture("HR_PayslipDocuments"))
		{
			using var reportResponse = await Client.PostAsJsonAsync("/api/hr/reports/preview", reportRequest, JsonOptions);
			reportResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await reportResponse.Content.ReadAsStringAsync());
			var report = (await reportResponse.Content.ReadFromJsonAsync<HrReportPreviewDto>(JsonOptions))!;
			report.TotalCount.ShouldBe(2);
			var unavailable = report.Rows.ShouldHaveSingleItem();
			unavailable["month"].ShouldBe("2026-09");
			unavailable["status"].ShouldBe("Unavailable");
			unavailable["netPay"].ShouldBeNull();
			report.Totals["netPay"].ShouldBe(10000m);
			reportCommands.Commands.Count.ShouldBe(1);
			reportCommands.Commands.ShouldNotContain(sql => sql.Contains("COUNT(", StringComparison.OrdinalIgnoreCase)
				|| sql.Contains("SUM(", StringComparison.OrdinalIgnoreCase));
		}
		reportRequest.Page = 2;
		using (var reportCommands = new SelectCommandCapture("HR_PayslipDocuments"))
		{
			using var reportResponse = await Client.PostAsJsonAsync("/api/hr/reports/preview", reportRequest, JsonOptions);
			reportResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await reportResponse.Content.ReadAsStringAsync());
			var report = (await reportResponse.Content.ReadFromJsonAsync<HrReportPreviewDto>(JsonOptions))!;
			report.TotalCount.ShouldBe(2);
			var row = report.Rows.ShouldHaveSingleItem();
			row["month"].ShouldBe(Month);
			row["employeeName"].ShouldBe("Frozen Synthetic Staff");
			row["netPay"].ShouldBe("10000.00");
			row["status"].ShouldBe("Issued");
			report.Totals["netPay"].ShouldBe(10000m);
			reportCommands.Commands.Count.ShouldBe(1);
		}
		var query = $"employeeId={employee.Id}&monthYear={Month}";
		var availability = await Client.GetFromJsonAsync<SalarySlipAvailabilityDto>($"/api/payroll/salary-slips/availability?{query}", JsonOptions);
		availability!.Status.ShouldBe("AVAILABLE");
		availability.MonthYear.ShouldBe("2026-10");
		var history = await Client.GetFromJsonAsync<SalarySlipAvailabilityDto>($"/api/payroll/salary-slips/availability?{query}&academicYearId={Guid.NewGuid()}", JsonOptions);
		history!.Status.ShouldBe("AVAILABLE");
		availability.CanViewPayslip.ShouldBeTrue();
		using var detailResponse = await Client.GetAsync($"/api/payroll/salary-slips?{query}");
		detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await detailResponse.Content.ReadAsStringAsync());
		var result = await detailResponse.Content.ReadFromJsonAsync<SalarySlipResponse>(JsonOptions);
		result!.DocumentId.ShouldBe(documentId);
		result.Status.ShouldBe(paid ? "Paid" : "Finalized");
		foreach (var path in new[] { "pdf", "pdf-preview", "preview-pdf" })
			(await Client.GetByteArrayAsync($"/api/payroll/salary-slips/{path}?{query}")).ShouldBe(pdf);
		(await Client.GetByteArrayAsync($"/api/payroll/payslip-documents/{documentId}/pdf")).ShouldBe(pdf);

		using var foreign = await Factory.CreateOtherSchoolAdminAsync();
		foreach (var path in new[] { "", "/availability", "/pdf", "/pdf-preview", "/preview-pdf" })
			await AssertHiddenAsync(foreign, $"/api/payroll/salary-slips{path}?{query}");
	}

	[Fact]
	public async Task Availability_requires_exact_view_permission_and_rejects_foreign_staff()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "AvailabilityDenied");
		var path = $"/api/payroll/salary-slips/availability?employeeId={employee.Id}&monthYear={Month}";
		using var denied = Factory.CreateClient();
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "HR.PayrollManagement.RunPayroll.Lock");
		(await denied.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await denied.GetAsync("/api/payroll/payslip-documents/issued")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		denied.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, View);
		(await denied.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await denied.GetAsync("/api/payroll/payslip-documents/issued")).StatusCode.ShouldBe(HttpStatusCode.OK);
		using var foreign = await Factory.CreateOtherSchoolAdminAsync();
		await AssertHiddenAsync(foreign, path);
		await AssertHiddenAsync(foreign, $"/api/payroll/salary-slips?employeeId={employee.Id}&monthYear={Month}");
		using var unassigned = CreateClientAs(Guid.NewGuid());
		await unassigned.GetAsync(path).ShouldRejectAsync(HRErrorCodes.TakeAttendanceMediumStageOutOfScope, HttpStatusCode.Forbidden);
		await unassigned.GetAsync("/api/payroll/payslip-documents/issued").ShouldRejectAsync(HRErrorCodes.TakeAttendanceMediumStageOutOfScope, HttpStatusCode.Forbidden);
	}

	private static async Task AssertHiddenAsync(HttpClient foreign, string path)
	{
		using var response = await foreign.GetAsync(path);
		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		await response.ShouldDenyWithoutDataAsync("documentId");
		var body = await response.Content.ReadAsStringAsync();
		body.ShouldNotContain("employeeId", Case.Insensitive);
		body.ShouldNotContain("Frozen Synthetic Staff");
	}

	private async Task AssertUnavailableAsync(string query)
	{
		foreach (var path in new[] { "", "/pdf", "/pdf-preview", "/preview-pdf" })
		{
			using var response = await Client.GetAsync($"/api/payroll/salary-slips{path}?{query}");
			response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
			(await response.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayslipNotAvailable);
		}
	}

	private async Task InTenantAsync(Func<IServiceProvider, Task> action)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Tenant);
		using var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
			[new Claim(AbpClaimTypes.UserId, Actor.ToString()), new Claim(AbpClaimTypes.TenantId, Tenant.ToString())], "SyntheticFixture")));
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(services);
		await unit.CompleteAsync();
	}
}
