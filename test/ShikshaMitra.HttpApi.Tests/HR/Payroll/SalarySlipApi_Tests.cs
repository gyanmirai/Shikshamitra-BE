using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class SalarySlipApi_Tests : ShikshaMitraApiTestBase
{
	private const string BaseUrl = "/api/payroll/salary-slips";

	public SalarySlipApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	#region Tier 1 — Important

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Draft_Payslip_Should_Refresh_When_Snapshot_Line_Items_Change_With_Same_Totals()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayslipLineRefresh");
		const string month = "2026-05";
		await SeedDraftSnapshotAsync(employeeId, month);
		await MutatePayrollSnapshotAsync(employeeId, month, snapshot =>
			SetTemporarySnapshotLines(snapshot, "May Temp Earning", 100m, 10m));

		var original = await GetDraftFromSnapshotAsync(employeeId, month);
		original.Earnings.ShouldContain(x => x.Name == "May Temp Earning" && x.Amount == 100m && x.IsTemp);

		await MutatePayrollSnapshotAsync(employeeId, month, snapshot =>
			SetTemporarySnapshotLines(snapshot, "Renamed May Temp Earning", 100m, 10m));

		var refreshed = await GetDraftFromSnapshotAsync(employeeId, month);
		refreshed.Id.ShouldBe(original.Id);
		refreshed.TotalEarning.ShouldBe(original.TotalEarning);
		refreshed.TotalDeduction.ShouldBe(original.TotalDeduction);
		refreshed.NetSalary.ShouldBe(original.NetSalary);
		refreshed.Earnings.ShouldNotContain(x => x.Name == "May Temp Earning");
		refreshed.Earnings.ShouldContain(x => x.Name == "Renamed May Temp Earning" && x.Amount == 100m && x.IsTemp);
		await AssertPublicPayslipUnavailableAsync(employeeId, month);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Draft_Payslip_Should_Mirror_Unlocked_Payroll_Snapshot()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayslipFreshSnapshot");
		const string month = "2026-02";
		await SeedDraftSnapshotAsync(employeeId, month);
		var original = await GetDraftFromSnapshotAsync(employeeId, month);
		original.TotalEarning.ShouldBe(0m);
		original.TotalDeduction.ShouldBe(0m);

		await MutatePayrollSnapshotAsync(employeeId, month, snapshot =>
			SetTemporarySnapshotLines(snapshot, "Snapshot Temp Earning", 100m, 50m));

		var refreshed = await GetDraftFromSnapshotAsync(employeeId, month);
		refreshed.Id.ShouldBe(original.Id);
		refreshed.Status.ShouldBe(SalarySlipStatus.Draft);
		refreshed.Earnings.ShouldContain(x => x.Name == "Snapshot Temp Earning" && x.Amount == 100m && x.IsTemp);
		refreshed.Deductions.ShouldContain(x => x.Name == "Snapshot Temp Deduction" && x.Amount == 50m && x.IsTemp);
		refreshed.TotalEarning.ShouldBe(100m);
		refreshed.TotalDeduction.ShouldBe(50m);
		refreshed.NetSalary.ShouldBe(50m);
		await AssertPublicPayslipUnavailableAsync(employeeId, month);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Salary_Slip()
	{
		var (employeeId, documentId) = await IssueAprilSlipAsync();
		var slip = await GetSalarySlipResponseAsync(employeeId, "APRIL-2026");
		slip.MonthYear.ShouldBe("APRIL-2026");
		slip.DocumentId.ShouldBe(documentId);
	}

	[Theory]
	[InlineData("APRIL-2026")]
	[InlineData("April-2026")]
	[InlineData("Apr-2026")]
	[InlineData("2026-04")]
	[InlineData("2026-04-15")]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Salary_Slip_Should_Accept_Run_Payroll_Month_Formats_And_Normalize_Response(
		string monthYear)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(
			Client,
			$"SlipMonth{Guid.NewGuid():N}",
			dateOfJoining: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		var documentId = await SeedIssuedSalarySlipAsync(employee.Id, "2026-04");

		var slip = await GetSalarySlipResponseAsync(employee.Id, Uri.EscapeDataString(monthYear));

		slip.MonthYear.ShouldBe("APRIL-2026");
		slip.DocumentId.ShouldBe(documentId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Salary_Slip_Pdf()
	{
		var (employeeId, documentId) = await IssueAprilSlipAsync();
		using var response = await Client.GetAsync($"{BaseUrl}/pdf?employeeId={employeeId}&monthYear=APRIL-2026");
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		response.Content.Headers.ContentType?.MediaType.ShouldBe("application/pdf");
		response.Content.Headers.ContentDisposition!.FileNameStar.ShouldBe($"Payslip_{employeeId:N}_APRIL-2026.pdf");
		var bytes = await response.Content.ReadAsByteArrayAsync();
		bytes.ShouldBe(SeededPdf(documentId));
		(await GetSalarySlipResponseAsync(employeeId, "APRIL-2026")).DocumentId.ShouldBe(documentId);
	}

	private async Task<(Guid EmployeeId, Guid DocumentId)> IssueAprilSlipAsync()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"AprilSlip{Guid.NewGuid():N}",
			dateOfJoining: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		return (employee.Id, await SeedIssuedSalarySlipAsync(employee.Id, "2026-04"));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Error_For_Missing_Params()
	{
		var response = await Client.GetAsync(BaseUrl);

		await response.ShouldRejectFieldsAsync("monthYear", "employeeId");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Error_For_Invalid_Month_Format()
	{
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "InvalidMonth");
		using var response = await Client.GetAsync($"{BaseUrl}?employeeId={employeeId}&monthYear=invalid");

		await response.ShouldRejectAsync("HR:Payroll:030005");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Salary_Slip_Should_Be_Unavailable_Without_Issued_Evidence()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "UnissuedPayslip");
		await AssertPublicPayslipUnavailableAsync(employeeId, "JUNE-2026");
		using var pdf = await Client.GetAsync($"{BaseUrl}/pdf?employeeId={employeeId}&monthYear=JUNE-2026");
		await pdf.ShouldRejectAsync(HRErrorCodes.PayslipNotAvailable);
	}

	#endregion

	private async Task AssertPublicPayslipUnavailableAsync(Guid employeeId, string monthYear)
	{
		using var response = await Client.GetAsync($"{BaseUrl}?employeeId={employeeId}&monthYear={monthYear}");
		var body = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
		using var failure = JsonDocument.Parse(body);
		failure.RootElement.GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.PayslipNotAvailable);
	}

	private async Task SeedDraftSnapshotAsync(Guid employeeId, string monthYear)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await services.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>()
			.InsertAsync(new(Guid.NewGuid(), tenantId, monthYear, employeeId)
			{
				DayCalculationMode = "total-month-days"
			});
		await uow.CompleteAsync();
	}

	private async Task<SalarySlip> GetDraftFromSnapshotAsync(Guid employeeId, string monthYear)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var existing = await services.GetRequiredService<ISalarySlipRepository>().GetByEmployeeAndMonthAsync(employeeId, monthYear);
		var slip = existing == null
			? await services.GetRequiredService<SalarySlipSnapshotGenerationService>().GenerateOrGetFromSnapshotAsync(employeeId, monthYear)
			: await services.GetRequiredService<SalarySlipDraftFreshnessService>().EnsureFreshAsync(existing);
		await uow.CompleteAsync();
		return slip;
	}

	private static void SetTemporarySnapshotLines(
		PayrollRunItemSnapshot snapshot, string earningName, decimal earning, decimal deduction)
	{
		snapshot.EarningComponentsJson = JsonSerializer.Serialize(new[]
		{
			new RunPayrollComponentItem { Name = earningName, Amount = (double)earning, IsTemp = true }
		});
		snapshot.DeductionComponentsJson = JsonSerializer.Serialize(new[]
		{
			new RunPayrollComponentItem { Name = "Snapshot Temp Deduction", Amount = (double)deduction, IsTemp = true }
		});
		snapshot.TotalDeduction = deduction;
		snapshot.NetPay = earning - deduction;
	}

	private async Task MutatePayrollSnapshotAsync(
		Guid employeeId,
		string monthYear,
		Action<PayrollRunItemSnapshot> mutate)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var snapshotRepository = scope.ServiceProvider.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var query = await snapshotRepository.GetQueryableAsync();
			var snapshot = query.Single(x => x.EmployeeId == employeeId && x.MonthYear == monthYear);
			mutate(snapshot);
			await snapshotRepository.UpdateAsync(snapshot, autoSave: false);
			await uow.CompleteAsync();
		}
	}

	private static byte[] SeededPdf(Guid documentId) =>
		System.Text.Encoding.ASCII.GetBytes($"%PDF-1.7\n% synthetic document {documentId:N}\n%%EOF");

	private async Task<Guid> SeedIssuedSalarySlipAsync(Guid employeeId, string monthYear)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var currentTenant = services.GetRequiredService<ICurrentTenant>();
		var uowManager = services.GetRequiredService<IUnitOfWorkManager>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var documentId = Guid.NewGuid();
		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var snapshot = new PayrollRunItemSnapshot(Guid.NewGuid(), tenantId, monthYear, employeeId) { NetPay = 100m };
			var salarySlip = await services.GetRequiredService<SalarySlipSnapshotWriter>().GenerateOrGetSalarySlipFromSnapshotAsync(
				snapshot, [new("Basic", 100m)], [], [], DayCalculationType.TotalMonthDays);
			salarySlip.FinalizeSlip();
			await services.GetRequiredService<ISalarySlipRepository>().UpdateAsync(salarySlip);
			var facts = new SalarySlipDto
			{
				Id = salarySlip.Id,
				EmployeeId = employeeId,
				MonthYear = monthYear,
				DocumentId = documentId,
				DocumentRevision = 1,
				NetSalary = 100m
			};
			await services.GetRequiredService<IRepository<PayslipDocument, Guid>>().InsertAsync(new(
				documentId, tenantId, salarySlip.Id, employeeId, monthYear, 1, DateTime.UtcNow,
				Guid.Parse(TestAuthHandler.TestUserId), JsonSerializer.Serialize(facts), SeededPdf(documentId)));
			await uow.CompleteAsync();
		}
		return documentId;
	}

	private async Task<SalarySlipResponse> GetSalarySlipResponseAsync(Guid employeeId, string monthYear)
	{
		var response = await Client.GetAsync($"{BaseUrl}?employeeId={employeeId}&monthYear={monthYear}");
		var body = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
		var slip = await response.Content.ReadFromJsonAsync<SalarySlipResponse>(JsonOptions);
		slip.ShouldNotBeNull();
		return slip;
	}
}
