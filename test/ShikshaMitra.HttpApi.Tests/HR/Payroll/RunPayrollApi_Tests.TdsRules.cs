using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll;

public partial class RunPayrollApi_Tests
{
	private async Task<SalaryTdsPreview> PreviewTdsAsync(string month, decimal salary, decimal paid = 0)
	{
		using var response = await Client.PostAsJsonAsync($"{BaseUrl}/tds-preview", new SalaryTdsPreviewRequest(month, salary, paid));
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<SalaryTdsPreview>())!;
	}

	[PayrollWorkflowPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Tds_preview_selects_published_month_and_revision_and_checks_permissions()
	{
		using var viewer = Factory.CreateClient();
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View);
		using var denied = await viewer.PostAsJsonAsync($"{BaseUrl}/tds-preview", new SalaryTdsPreviewRequest("2026-04", 1000000m, 0m));
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await viewer.GetAsync($"{BaseUrl}/tds-availability?month=2026-04")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await PreviewTdsAsync("2027-04", 1000000m)).Status.ShouldBe("RULES_UNAVAILABLE");
		(await PreviewTdsAsync("2027-03", 5075000.01m)).Status.ShouldBe("MANUAL_REVIEW");
		(await PreviewTdsAsync("2027-03", 1000000m, 1)).Status.ShouldBe("EXCESS_WITHHELD");

		// Synthetic schedules in a separate year prove new rules take effect without changing the application.
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var schedule = new SalaryTdsSchedule(10000, 100000, .05m, 9999999m, [new(0, 0), new(100000, .10m)]);
		var first = new SalaryTdsRule(Guid.NewGuid(), 2034, 1, new DateOnly(2034, 4, 1), schedule);
		var second = new SalaryTdsRule(Guid.NewGuid(), 2034, 2, new DateOnly(2034, 7, 1), schedule with { CessRate = .10m });
		using (var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			await services.GetRequiredService<IRepository<SalaryTdsRule, Guid>>().InsertManyAsync([first, second]);
			await unit.CompleteAsync();
		}
		(await Client.GetFromJsonAsync<bool>($"{BaseUrl}/tds-availability?month=2034-06")).ShouldBeTrue();
		var june = await PreviewTdsAsync("2034-06", 1110000m);
		june.RuleId.ShouldBe(first.Id);
		june.MonthlyTax.ShouldBe(10500m);
		var july = await PreviewTdsAsync("2034-07", 1110000m);
		july.RuleId.ShouldBe(second.Id);
		july.AnnualTax.ShouldBe(110000m);
		(await PreviewTdsAsync("2035-03", 1110000m, 100000m)).MonthlyTax.ShouldBe(10000m);
		(await PreviewTdsAsync("2035-04", 1110000m)).Status.ShouldBe("RULES_UNAVAILABLE");
	}
}
