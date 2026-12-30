using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using ShikshaMitra.HR.Reports;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.HR.Payroll;

public partial class SalaryPaymentPostgres_Tests
{
	private static async Task<SalaryPaymentMonthDto> PageAsync(HttpClient api, string month, string query)
	{
		using var response = await api.GetAsync($"{Root}?monthYear={month}&{query}");
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		return (await response.Content.ReadFromJsonAsync<SalaryPaymentMonthDto>())!;
	}

	private static async Task<SalaryPaymentSelectionDto> SelectionAsync(HttpClient api, object input)
	{
		using var response = await api.PostAsJsonAsync($"{Root}/selection", input);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		return (await response.Content.ReadFromJsonAsync<SalaryPaymentSelectionDto>())!;
	}

	private static async Task VerifyPagesAsync(HttpClient api, string month, List<SalaryPaymentRowDto> all)
	{
		var first = await PageAsync(api, month, "status=unpaid&maxResultCount=2&sorting=employeeName%20asc");
		first.TotalCount.ShouldBe(6);
		first.Summary.ShouldBe(new SalaryPaymentSummaryDto(6, 0, 0, all.Sum(x => x.NetPay), 0m, 0m));
		first.Items.Count.ShouldBe(2);
		var next = await PageAsync(api, month, "status=unpaid&skipCount=2&maxResultCount=4");
		first.Items.Concat(next.Items).ShouldBe(all);
		(await PageAsync(api, month, "status=paid")).Items.ShouldBeEmpty();
		var active = await PageAsync(api, month, "status=unpaid&search=payment&sorting=netPay%20desc" +
			"&filters[0].column=sheetIssue&filters[0].type=equals&filters[0].value=Correction%20pending" +
			"&filters[1].column=sheetIssue&filters[1].type=equals&filters[1].value=Bank%20details%20missing" +
			"&filters[2].column=netPay&filters[2].type=between&filters[2].value=1&filters[2].maximum=10000");
		active.Summary.ShouldBe(first.Summary);
		active.TotalCount.ShouldBe(3);
		active.Items.ShouldAllBe(x => x.SheetIssue != null);
		var chosen = await SelectionAsync(api, new
		{
			monthYear = month, filters = new[] { new { column = "sheetIssue", type = "equals", value = "Ready" } }
		});
		chosen.Items.Count.ShouldBe(3);
		chosen.Items.ShouldAllBe(x => x.BankRevision != null);
		var visible = await PageAsync(api, month, "status=unpaid&sorting=maskedAccountNumber%20desc" +
			"&filters[0].column=maskedAccountNumber&filters[0].type=contains&filters[0].value=XXXX5678");
		visible.Items.Single().EmployeeName.ShouldContain("PaymentReady");
		var hidden = await PageAsync(api, month, "status=unpaid&filters[0].column=maskedAccountNumber" +
			"&filters[0].type=contains&filters[0].value=0012345678");
		hidden.TotalCount.ShouldBe(0);
		foreach (var invalid in new[] { "maxResultCount=101", "skipCount=-1", "status=all&sorting=AccountNumber",
			"status=unpaid&filters[0].column=netPay&filters[0].type=between&filters[0].value=10&filters[0].maximum=1" })
			(await api.GetAsync($"{Root}?monthYear={month}&{invalid}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	private static async Task VerifyPaymentExportAsync(SalaryPaymentPostgresFactory factory, HttpClient api, string month)
	{
		const string exports = "/api/hr/table-exports";
		const string search = "COPY1";
		var request = new HrTableExportRequest
		{
			Table = "hr-salary-payments", Format = "excel",
			Query = JsonSerializer.SerializeToElement(new
			{
				monthYear = month, status = "unpaid", search,
				criteria = new
				{
					search, filters = new object[] { new { column = "netPay", type = "between", value = new { min = 1, max = 10000 } },
						new { column = "sheetIssue", type = "equals", value = "Ready" } },
					sorts = new[] { new { column = "maskedAccountNumber", direction = "desc" } }
				}
			}),
			Columns = [new() { Id = "employeeName", Label = "Staff" }, new() { Id = "netPay", Label = "Net pay" },
				new() { Id = "maskedAccountNumber", Label = "Bank account" }, new() { Id = "sheetIssue", Label = "Sheet" }]
		};
		factory.PageProbe.BankRows.Clear();
		using var response = await api.PostAsJsonAsync(exports, request);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		var job = (await response.Content.ReadFromJsonAsync<HrTableExportStatus>())!;
		var attempt = Guid.Empty;
		await InTenantAsync(factory, async services =>
		{
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			attempt = await db.Set<HrReportRun>().Where(x => x.Id == job.Id).Select(x => x.AttemptId).SingleAsync();
		});
		factory.PageProbe.BankRows.ShouldBeEmpty();
		using var scope = factory.Services.CreateScope();
		var sources = scope.ServiceProvider.GetRequiredService<HrTableExportSources>();
		(await sources.PresentationAsync(request, "UTC")).Parameters.TimeZone.ShouldBe("Asia/Kolkata");
		await scope.ServiceProvider.GetRequiredService<HrTableExportJob>().ExecuteAsync(new()
		{
			RunId = job.Id, TenantId = EsiPayrollWorkflowScenario.Tenant, AttemptId = attempt
		});
		var reads = factory.PageProbe.BankRows.Count;
		var status = (await api.GetFromJsonAsync<HrTableExportStatus>($"{exports}/{job.Id}"))!;
		status.Status.ShouldBe("Completed", status.Error);
		status.RowCount.ShouldBe(112);
		factory.PageProbe.BankRows.Count(x => x > 101).ShouldBe(1, "Only one encrypted candidate scan across both pages.");
		reads.ShouldBe(3, "One candidate stream and two bounded bank pages.");
		using var workbook = new XLWorkbook(new MemoryStream(await api.GetByteArrayAsync($"{exports}/{job.Id}/download")));
		factory.PageProbe.BankRows.Count.ShouldBe(reads, "Polling and downloading must only recheck access.");
		var cells = workbook.Worksheet("Report").CellsUsed().Select(x => x.GetString()).ToList();
		cells.Count(x => x.Contains("XXXX4444", StringComparison.Ordinal)).ShouldBe(112);
		cells.ShouldNotContain(x => x.Contains("4444444444", StringComparison.Ordinal));
		request.Columns.Add(new() { Id = "bankRevision", Label = "Revision" });
		(await api.PostAsJsonAsync(exports, request)).IsSuccessStatusCode.ShouldBeFalse();
	}
}
