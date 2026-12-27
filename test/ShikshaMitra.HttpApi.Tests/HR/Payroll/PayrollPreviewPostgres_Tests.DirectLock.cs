using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Shouldly;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll;

public partial class PayrollPreviewPostgres_Tests
{
	private async Task MeasureDirectLockAsync(string month)
	{
		await PayrollTestHelper.SetSchoolProfileForTestAsync(Factory, "Synthetic payroll school", "Synthetic school address");
		var (year, number, _) = PayrollRunRules.ParseMonth(month);
		var bank = await PayrollTestHelper.CreatePayrollBankForMonthAsync(Factory, Client, new DateTime(year, number, 1));
		var issued = new HashSet<Guid>();
		foreach (var size in new[] { 1, 51 })
		{
			var run = await StartAsync(month);
			await ExecuteAsync(run.Id);
			var page = await GetAndReadAsync<RunPayrollResponse>($"{Previews}/{run.Id}/employees?pageSize=100&search=PayrollPerf");
			var rows = page.Items.Where(x => !issued.Contains(x.EmployeeId) && !x.IsLocked &&
					!x.IssueCodes.Any(PayrollLockPreconditionGuard.IsBlockingLockIssue))
				.Take(size).ToDictionary(x => x.EmployeeId);
			rows.Count.ShouldBe(size);
			var ids = rows.Keys.ToList();
			Guid? draftId = null;
			if (size == 1)
			{
				using var scope = Factory.Services.CreateScope();
				using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantId);
				await WithDatabaseAsync(async _ =>
				{
					var generator = scope.ServiceProvider.GetRequiredService<SalarySlipSnapshotGenerationService>();
					draftId = (await generator.GenerateOrGetFromSnapshotAsync(ids.Single(), month)).Id;
				});
			}
			using var review = await Client.PostAsJsonAsync("/api/payroll/run/reviews", new PayrollRunReviewRequest
			{
				OperationId = Guid.NewGuid(), PreviewRunId = run.Id, AcademicYearId = run.AcademicYearId,
				Month = month, EmployeeIds = ids
			});
			review.StatusCode.ShouldBe(HttpStatusCode.OK, await review.Content.ReadAsStringAsync());
			var command = new RunPayrollRequest
			{
				OperationId = Guid.NewGuid(), PreviewRunId = run.Id, AcademicYearId = run.AcademicYearId,
				BankAccountId = bank, Month = month, EmployeeIds = ids
			};
			var before = factory.Barrier.IssuanceReads;
			var selects = factory.Barrier.ReadCounts.Selects;
			var started = Stopwatch.GetTimestamp();
			using var response = await Client.PostAsJsonAsync("/api/payroll/run", command);
			var elapsed = Stopwatch.GetElapsedTime(started);
			var after = factory.Barrier.IssuanceReads;
			output.WriteLine($"PERFORMANCE: direct lock {size} staff, {elapsed.TotalSeconds:F3}s, " +
				$"SELECTs={factory.Barrier.ReadCounts.Selects - selects}, slips={after.Slips - before.Slips}, " +
				$"documents={after.Documents - before.Documents}, revisions={after.Revisions - before.Revisions}");
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			(await response.Content.ReadFromJsonAsync<PayrollLockResponse>(JsonOptions))!.EmployeesProcessed.ShouldBe(size);
			(after.Slips - before.Slips).ShouldBeInRange(1, 3);
			(after.Documents - before.Documents).ShouldBe(draftId.HasValue ? 1 : 0);
			(after.Revisions - before.Revisions).ShouldBeInRange(1, 4);
			issued.UnionWith(ids);
			using var replay = await Client.PostAsJsonAsync("/api/payroll/run", command);
			replay.StatusCode.ShouldBe(HttpStatusCode.OK, await replay.Content.ReadAsStringAsync());
			await WithDatabaseAsync(async db =>
			{
				var documents = await db.Set<PayslipDocument>().AsNoTracking()
					.Where(x => x.MonthYear == month && ids.Contains(x.EmployeeId)).ToListAsync();
				documents.Count.ShouldBe(size);
				documents.Select(x => x.EmployeeId).Order().ShouldBe(ids.Order());
				foreach (var document in documents)
				{
					document.Revision.ShouldBe(1);
					if (draftId.HasValue) document.SalarySlipId.ShouldBe(draftId.Value);
					var facts = PayslipIssuanceService.ReadFacts(document, SalarySlipStatus.Finalized);
					facts.EmployeeId.ShouldBe(document.EmployeeId);
					facts.NetSalary.ShouldBe(rows[document.EmployeeId].NetPay);
					Convert.ToHexString(SHA256.HashData(document.Pdf)).ShouldBe(document.Sha256);
					var basis = FrozenPayrollAttendanceBasis.Read(document.CorrectionBasisVersion, document.CorrectionBasisJson)!;
					basis.EmployeeId.ShouldBe(document.EmployeeId);
					basis.RootSourceDocumentId.ShouldBe(document.Id);
				}
			});
		}
	}
}
