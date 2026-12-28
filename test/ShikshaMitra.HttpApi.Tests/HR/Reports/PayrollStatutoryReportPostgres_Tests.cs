using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Reports;

[Trait("Database", "PostgreSQL")]
[Collection(ApiTestCollection.Name)]
public class PayrollStatutoryReportPostgres_Tests(HrReportingPostgresFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<HrReportingPostgresFactory>
{
	private const string Root = "/api/hr/reports";
	private static readonly Guid Tenant = Guid.Parse(TestAuthHandler.TestTenantId);

	[HrReportingPostgresFact]
	public async Task Statutory_reports_match_issued_payslips_and_leave_out_unlocked_staff()
	{
		await PrepareAsync();
		var workflow = new EsiPayrollWorkflowScenario(Factory);
		var month = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		await workflow.ConfigureAsync(true);
		var rule = await PayrollTestHelper.CreatePfRuleAsync(Client, "StatutoryReport");

		var esiStaff = await EmployeeTestHelper.CreateEmployeeAsync(Client, "StatutoryEsi", dateOfJoining: month);
		await workflow.EnrollAsync(esiStaff.Id, "1234567890");
		await workflow.SaveCompensationAsync(esiStaff.Id, month, "GROSS", 10000m);
		var member = await CreatePfStaffAsync("StatutoryPension", true);
		var unanswered = await CreatePfStaffAsync("StatutoryUnanswered", null);
		var unlocked = await CreatePfStaffAsync("StatutoryUnlocked", true);
		foreach (var id in new[] { esiStaff.Id, member, unanswered, unlocked })
		{
			await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.ActivateAsync(id));
			await workflow.SeedAttendanceAsync(id, month);
		}
		var run = await workflow.CalculateAsync(month);
		foreach (var id in new[] { esiStaff.Id, member, unanswered })
		{
			await workflow.ReviewAsync(run.Id, id, month);
			await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.LockAsync(run.Id, id, month));
		}

		var pf = await GenerateAsync("pf-contributions", month);
		pf.Rows.Count.ShouldBe(2);
		pf.Warnings.ShouldContain(x => x.StartsWith("3 of ") && x.EndsWith(" staff finalized across the school."));
		pf.Warnings.ShouldContain("2 of 3 issued payslips in this selection include PF.");
		pf.Warnings.ShouldContain("Staff to check before filing: 1.");
		pf.Warnings.ShouldContain("Pension totals are incomplete. Staff left out because their pension share is unknown: 1.");
		var answered = pf.Rows.Single(x => Text(x, "checks") == "None");
		var saved = await PayslipAsync(member, month);
		var wages = Amount(answered, "pfWages")!.Value;
		wages.ShouldBeInRange(10000m, 20000m);
		Text(answered, "uanNumber").ShouldBe("100000000001");
		Amount(answered, "pensionWages").ShouldBe(wages);
		Amount(answered, "staffPf").ShouldBe(saved.Deductions.Single(x => x.Name.Contains("Provident")).Amount);
		Amount(answered, "pensionShare").ShouldBe(Math.Round(wages * 0.0833m, 0, MidpointRounding.AwayFromZero));
		(Amount(answered, "pensionShare") + Amount(answered, "schoolPfShare")).ShouldBe(Amount(answered, "schoolPf"));
		Amount(answered, "schoolPf").ShouldBe(Math.Round(wages * 0.12m, 0, MidpointRounding.AwayFromZero));
		var open = pf.Rows.Single(x => Text(x, "checks") != "None");
		Text(open, "checks").ShouldBe("Pension membership is not answered.");
		Amount(open, "pensionShare").ShouldBeNull();

		var esi = await GenerateAsync("esi-contributions", month);
		var covered = esi.Rows.ShouldHaveSingleItem();
		Text(covered, "insuranceNumber").ShouldBe("1234567890");
		Amount(covered, "esiWages").ShouldBe(10000m);
		Amount(covered, "staffEsi").ShouldBe(75m);
		Amount(covered, "schoolEsi").ShouldBe(325m);
		Amount(covered, "totalEsi").ShouldBe(400m);

		var tax = await GenerateAsync("professional-tax", month);
		tax.Rows.Count.ShouldBe(3);
		tax.Rows.ShouldAllBe(x => Text(x, "state") == "IN-GJ" && Text(x, "checks") == "None");
		tax.Rows.Sum(x => Amount(x, "professionalTax")).ShouldBe(400m);

		async Task<Guid> CreatePfStaffAsync(string name, bool? pensionMember)
		{
			var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, name, dateOfJoining: month);
			await InTenantAsync(async services => await services.GetRequiredService<IRepository<EmployeeStatutoryProfileVersion, Guid>>()
				.InsertAsync(new(Guid.NewGuid(), Tenant, employee.Id, month, new PayrollStatutoryProfile
				{
					ApplyPf = true, PfNumber = "GJ/TEST/1", UanNumber = "100000000001", PensionMember = pensionMember,
					ApplyEsic = false, EsicDisabledReason = "Synthetic salary above the ESI limit"
				}, Guid.NewGuid(), "FIXTURE")));
			var templates = (await Client.GetFromJsonAsync<SalaryTemplateListDto>("/api/payroll/salary-templates/active", JsonOptions))!;
			var template = templates.Items.First(x => x.EditableVersion.Rules.Any(line => line.FormulaType == "EMPLOYEE_PROVIDENT_FUND"));
			await EsiPayrollWorkflowScenario.RequireSuccess(await Client.PutAsJsonAsync($"/api/payroll/employees/{employee.Id}/compensation",
				await PayrollTestHelper.BindEsiPolicyVersionAsync(Client, new SaveEmployeeCompensationDto
				{
					StatutoryProfile = "IN-GJ", TemplateVersionId = template.EditableVersion.Id, SalaryBasis = "GROSS", MonthlyAmount = 20000m,
					EffectiveMonth = month, PfApplicable = true, PfRuleId = rule.Id, PfEnrollment = new() { Membership = "EXISTING_MEMBER" },
					EsiPolicyId = template.EditableVersion.DefaultEsiPolicyId, IdempotencyKey = Guid.NewGuid().ToString("N")
				}), JsonOptions));
			return employee.Id;
		}
	}

	private async Task<(List<Dictionary<string, JsonElement>> Rows, List<string> Warnings)> GenerateAsync(string template, DateTime month)
	{
		var created = await Client.PostAsJsonAsync(Root + "/runs", new HrReportCreateRunDto
		{
			TemplateId = "builtin:" + template, Revision = 1, Parameters = new() { Period = "month", Month = month.ToString("yyyy-MM") }
		}, JsonOptions);
		await EsiPayrollWorkflowScenario.RequireSuccess(created);
		var run = (await created.Content.ReadFromJsonAsync<HrReportRunDto>(JsonOptions))!;
		var attempt = Guid.Empty;
		await InTenantAsync(async services => attempt = (await services.GetRequiredService<IRepository<HrReportRun, Guid>>().GetAsync(run.Id)).AttemptId);
		using (var services = Factory.Services.CreateScope())
			await services.ServiceProvider.GetRequiredService<HrReportingRunJob>().ExecuteAsync(new() { RunId = run.Id, TenantId = Tenant, AttemptId = attempt });
		var completed = (await Client.GetFromJsonAsync<HrReportRunDto>(Root + "/runs/" + run.Id, JsonOptions))!;
		completed.Status.ShouldBe("Completed", completed.ErrorMessage);
		foreach (var format in new[] { "excel", "pdf" })
		{
			(await Client.PostAsync($"{Root}/runs/{run.Id}/exports?format={format}", null)).EnsureSuccessStatusCode();
			using var services = Factory.Services.CreateScope();
			await services.ServiceProvider.GetRequiredService<HrReportingRenderJob>().ExecuteAsync(new() { RunId = run.Id, TenantId = Tenant, Format = format });
			var file = await Client.GetByteArrayAsync($"{Root}/runs/{run.Id}/download?format={format}");
			file.Length.ShouldBeGreaterThan(1000);
			if (format == "excel")
			{
				using var workbook = new XLWorkbook(new MemoryStream(file));
				workbook.Worksheet("Report").CellsUsed().ShouldContain(x => x.GetString() == "Check before filing");
			}
			if (Environment.GetEnvironmentVariable("HR_REPORTING_ARTIFACTS") is { Length: > 0 } folder)
				await File.WriteAllBytesAsync(Path.Combine(folder, template + (format == "excel" ? ".xlsx" : ".pdf")), file);
		}
		using var rows = JsonDocument.Parse(await Client.GetStringAsync(Root + "/runs/" + run.Id + "/rows"));
		return (rows.RootElement.GetProperty("rows").Deserialize<List<Dictionary<string, JsonElement>>>(JsonOptions)!, completed.Warnings);
	}

	private async Task<SalarySlipResponse> PayslipAsync(Guid employeeId, DateTime month) =>
		(await Client.GetFromJsonAsync<SalarySlipResponse>($"/api/payroll/salary-slips?employeeId={employeeId}&monthYear={month:yyyy-MM}", JsonOptions))!;

	private static decimal? Amount(Dictionary<string, JsonElement> row, string field) =>
		row[field].ValueKind == JsonValueKind.Null ? null : row[field].GetDecimal();
	private static string? Text(Dictionary<string, JsonElement> row, string field) => row[field].GetString();

	private async Task PrepareAsync()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		await InTenantAsync(async services =>
		{
			var users = services.GetRequiredService<IRepository<IdentityUser, Guid>>();
			var id = Guid.Parse(TestAuthHandler.TestUserId);
			if (await users.FindAsync(id) == null) await users.InsertAsync(new IdentityUser(id, "reporting-test", "reporting-test@example.invalid", Tenant));
			var month = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
			await services.GetRequiredService<IRepository<PfCoverageConfiguration, Guid>>().InsertAsync(
				new(Guid.NewGuid(), Tenant, month, true, "Disposable statutory report test", Guid.NewGuid().ToString("N")));
		});
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(Factory);
		await PayrollTestHelper.SetSchoolProfileForTestAsync(Factory, "Synthetic Reporting School", "Synthetic Test Road, Ahmedabad");
		var settings = (await Client.GetFromJsonAsync<PayslipSettingsDto>("/api/payroll/payslip-settings", JsonOptions))!;
		settings.IdempotencyKey = Guid.NewGuid();
		await EsiPayrollWorkflowScenario.RequireSuccess(await Client.PutAsJsonAsync("/api/payroll/payslip-settings", settings, JsonOptions));
	}

	private async Task InTenantAsync(Func<IServiceProvider, Task> action)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Tenant);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(scope.ServiceProvider);
		await unit.CompleteAsync();
	}
}
