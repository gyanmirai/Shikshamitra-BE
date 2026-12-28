using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.SalarySlips;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollPreviewRunAppService
{
	private async Task<(RunPayrollReadinessSummary Summary, PayrollPreviewStatusDto? Latest, bool IsCurrent)>
		ReadRegisterStatusAsync(string canonicalMonth, PayrollPreviewRun? latest, PayrollPreviewRun? workingRun,
			List<Guid> eligibleIds, HashSet<Guid> issuedIds, IQueryable<PayrollPreviewEmployee> allWorking,
			IQueryable<PayrollRunReview> reviewQuery, IQueryable<PayrollEmployeeClaim> submittedQuery,
			string[] blockingCodes, Guid[] resetIds)
	{
		var status = latest == null ? null : await ReadStatusAsync(latest);
		var isCurrent = workingRun != null && (workingRun.Id == latest?.Id ? status!.IsCurrent :
			workingRun.HasCurrentCalculationVersion && workingRun.InputRevision == await revisions.ReadMonthAsync(workingRun.Month));
		var summary = workingRun?.SummaryJson is { } json
			? JsonSerializer.Deserialize<RunPayrollReadinessSummary>(json)!
			: new RunPayrollReadinessSummary { Month = canonicalMonth };
		summary.EmployeeCount = eligibleIds.Union(issuedIds).Count();
		summary.LockedCount = issuedIds.Count;
		// Count the live, unissued population before applying search or page filters.
		var counts = workingRun == null ? null : await AsyncExecuter.FirstOrDefaultAsync(
			allWorking.Select(row => new
			{
				row.EmployeeId,
				Reviewed = reviewQuery.Any(mark => mark.EmployeeId == row.EmployeeId),
				Submitted = submittedQuery.Any(claim => claim.EmployeeId == row.EmployeeId),
				Blocked = row.RegisterIssueCodes.Intersect(blockingCodes).Any()
			}).GroupBy(_ => 1).Select(group => new
			{
				Reviewed = group.Count(x => x.Reviewed),
				Submitted = group.Count(x => x.Submitted),
				Blocked = group.Count(x => x.Blocked),
				Ready = group.Count(x => !x.Reviewed && !x.Submitted && !x.Blocked),
				Reset = group.Count(x => !x.Reviewed && !x.Submitted && Enumerable.Contains(resetIds, x.EmployeeId))
			}));
		summary.ReviewedCount = counts?.Reviewed ?? 0;
		summary.ReviewResetCount = counts?.Reset ?? 0;
		summary.BlockedCount = counts?.Blocked ?? 0;
		summary.ReadyForReviewCount = counts?.Ready ?? 0;
		summary.SubmittedCount = counts?.Submitted ?? 0;
		summary.CanLock = isCurrent && summary.BlockingIssues.Count == 0 && summary.ReviewedCount > 0;
		await LazyServiceProvider.LazyGetRequiredService<PayrollDocumentSchoolService>().ApplyReadinessAsync(summary);
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.StatusRead);
		return (summary, status, isCurrent);
	}
}
