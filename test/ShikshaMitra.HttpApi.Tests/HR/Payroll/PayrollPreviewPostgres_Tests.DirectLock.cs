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
using ShikshaMitra.Finance.Accounts.Incomes;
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
		using var reviewer = await CreateScopedTestClientAsync(Guid.NewGuid());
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
			using var review = await reviewer.PostAsJsonAsync("/api/payroll/run/reviews", new PayrollRunReviewRequest
			{
				OperationId = Guid.NewGuid(), PreviewRunId = run.Id, AcademicYearId = run.AcademicYearId,
				Month = month, EmployeeIds = ids
			});
			review.StatusCode.ShouldBe(HttpStatusCode.OK, await review.Content.ReadAsStringAsync());
			var reviewedStamps = new Dictionary<Guid, string>();
			string? draftStamp = null;
			await WithDatabaseAsync(async db =>
			{
				var snapshots = await db.Set<PayrollRunItemSnapshot>().AsNoTracking()
					.Where(x => x.MonthYear == month && ids.Contains(x.EmployeeId)).ToListAsync();
				snapshots.Count.ShouldBe(size);
				foreach (var snapshot in snapshots)
				{
					snapshot.IsLocked.ShouldBeFalse();
					snapshot.ReviewStatus.ShouldBe(ReviewStatuses.Reviewed);
					reviewedStamps.Add(snapshot.EmployeeId, snapshot.ConcurrencyStamp);
				}
				if (draftId.HasValue)
				{
					var draft = await db.Set<SalarySlip>().AsNoTracking().SingleAsync(x => x.Id == draftId.Value);
					draft.Status.ShouldBe(SalarySlipStatus.Draft);
					draftStamp = draft.ConcurrencyStamp;
				}
			});
			var command = new RunPayrollRequest
			{
				OperationId = Guid.NewGuid(), PreviewRunId = run.Id, AcademicYearId = run.AcademicYearId,
				BankAccountId = bank, Month = month, EmployeeIds = ids
			};
			if (size == 51) await VerifySecondBatchConflictAsync(command, reviewedStamps);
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
				var snapshots = await db.Set<PayrollRunItemSnapshot>().AsNoTracking()
					.Where(x => x.MonthYear == month && ids.Contains(x.EmployeeId)).ToListAsync();
				snapshots.Count.ShouldBe(size);
				foreach (var snapshot in snapshots)
				{
					snapshot.IsLocked.ShouldBeTrue();
					snapshot.ReviewStatus.ShouldBe(ReviewStatuses.Locked);
					snapshot.ConcurrencyStamp.ShouldNotBe(reviewedStamps[snapshot.EmployeeId]);
				}
				var slips = await db.Set<SalarySlip>().AsNoTracking()
					.Where(x => x.MonthYear == month && ids.Contains(x.EmployeeId)).ToDictionaryAsync(x => x.EmployeeId);
				slips.Count.ShouldBe(size);
				var expenseId = slips.Values.Select(x => x.PayrollExpenseId).Distinct().Single();
				expenseId.HasValue.ShouldBeTrue();
				var sourceKey = $"payroll:{expenseId!.Value:N}";
				var expense = await db.Set<Transaction>().AsNoTracking().SingleAsync(x => x.SourceKey == sourceKey);
				expense.BankAccountId.ShouldBe(bank);
				expense.Amount.ShouldBe(rows.Values.Sum(x => x.NetPay));
				(await db.Set<PayrollCommandReceipt>().CountAsync(x => x.Key == command.OperationId)).ShouldBe(1);
				var documents = await db.Set<PayslipDocument>().AsNoTracking()
					.Where(x => x.MonthYear == month && ids.Contains(x.EmployeeId)).ToListAsync();
				documents.Count.ShouldBe(size);
				documents.Select(x => x.EmployeeId).Order().ShouldBe(ids.Order());
				foreach (var document in documents)
				{
					document.Revision.ShouldBe(1);
					var slip = slips[document.EmployeeId];
					slip.Id.ShouldBe(document.SalarySlipId);
					slip.Status.ShouldBe(SalarySlipStatus.Finalized);
					slip.PayrollBankAccountId.ShouldBe(bank);
					slip.NetSalary.ShouldBe(rows[document.EmployeeId].NetPay);
					if (draftId.HasValue)
					{
						slip.Id.ShouldBe(draftId.Value);
						slip.ConcurrencyStamp.ShouldNotBe(draftStamp);
					}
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

	private async Task VerifySecondBatchConflictAsync(RunPayrollRequest command, Dictionary<Guid, string> reviewedStamps)
	{
		var ids = reviewedStamps.Keys.ToList();
		var injected = false;
		var previousExpenses = 0;
		await WithDatabaseAsync(async db =>
		{
			previousExpenses = await db.Set<Transaction>().CountAsync(x => x.BankAccountId == command.BankAccountId);
		});
		factory.LockSaves.BeforeSave = db =>
		{
			if (injected) return;
			var snapshots = db.ChangeTracker.Entries<PayrollRunItemSnapshot>()
				.Where(x => x.Entity.TenantId == TenantId && x.Entity.MonthYear == command.Month &&
					reviewedStamps.ContainsKey(x.Entity.EmployeeId) && x.Entity.IsLocked).ToArray();
			if (snapshots.Count(x => x.State == EntityState.Unchanged) != 50) return;
			var last = snapshots.SingleOrDefault(x => x.State == EntityState.Modified);
			if (last == null) return;
			// Simulate a stale read on the last row. EF must reject the mismatched UPDATE predicate.
			last.Property(x => x.ConcurrencyStamp).OriginalValue = Guid.NewGuid().ToString("N");
			injected = true;
		};
		try
		{
			using var failed = await Client.PostAsJsonAsync("/api/payroll/run", command);
			injected.ShouldBeTrue();
			failed.IsSuccessStatusCode.ShouldBeFalse();
			(await failed.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayrollBatchSaveFailed);
		}
		finally
		{
			factory.LockSaves.BeforeSave = null;
		}

		await WithDatabaseAsync(async db =>
		{
			var snapshots = await db.Set<PayrollRunItemSnapshot>().AsNoTracking()
				.Where(x => x.MonthYear == command.Month && ids.Contains(x.EmployeeId)).ToListAsync();
			snapshots.Count.ShouldBe(ids.Count);
			foreach (var snapshot in snapshots)
			{
				snapshot.IsLocked.ShouldBeFalse();
				snapshot.ReviewStatus.ShouldBe(ReviewStatuses.Reviewed);
				snapshot.ConcurrencyStamp.ShouldBe(reviewedStamps[snapshot.EmployeeId]);
			}
			(await db.Set<SalarySlip>().AnyAsync(x => x.MonthYear == command.Month && ids.Contains(x.EmployeeId))).ShouldBeFalse();
			(await db.Set<PayslipDocument>().AnyAsync(x => x.MonthYear == command.Month && ids.Contains(x.EmployeeId))).ShouldBeFalse();
			(await db.Set<PayslipDelivery>().AnyAsync(x => ids.Contains(x.EmployeeId))).ShouldBeFalse();
			(await db.Set<PayrollCommandReceipt>().AnyAsync(x => x.Key == command.OperationId)).ShouldBeFalse();
			(await db.Set<Transaction>().CountAsync(x => x.BankAccountId == command.BankAccountId)).ShouldBe(previousExpenses);
		});
	}
}
