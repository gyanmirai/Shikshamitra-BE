using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollPreviewRunAppService
{
	public virtual async Task<RunPayrollResponse> GetRegisterAsync(PayrollRegisterInput input)
	{
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.ServiceStarted);
		ValidatePage(input);
		if (input.Sort is not (null or "employeeName" or "payableDays" or "netPay" or "netPayDelta") ||
			input.ReviewState is not (null or "PENDING" or "REVIEWED" or "SUBMITTED" or "LOCKED") ||
			input.IssueClass is not (null or "CLEAN" or "CRITICAL" or "HAS_ISSUES"))
			throw new BusinessException("PAYROLL_REGISTER_CRITERIA_INVALID");
		var (year, month, internalMonth) = PayrollRunRules.ParseMonth(input.Month);
		var canonicalMonth = $"{year:0000}-{month:00}";
		var academicYear = await academicYearResolver.ResolveAsync(input.AcademicYearId, year, month);
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.AcademicYearResolved);
		var scopedStaff = await scopeResolver.GetScopedEmployeeQueryAsync(false);
		var scopedIds = scopedStaff.Select(x => x.Id);
		var eligibleIds = await PayrollScopedEmployeeResolver.ReadEligibleIdsAsync(scopedStaff, year, month, AsyncExecuter);
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.StaffScopeResolved);
		var scopedRuns = await GetScopedRunsAsync(canonicalMonth, academicYear, ScopeFingerprint(eligibleIds));
		var workingRun = await AsyncExecuter.FirstOrDefaultAsync(scopedRuns.Where(x => x.Status == "SUCCEEDED"));
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.PreviewResolved);
		var issuedSlips = await coverage.GetIssuedAsync(canonicalMonth, scopedStaff);
		var issuedIdsQuery = issuedSlips.Select(x => x.EmployeeId);
		// Without a preview, only issued slips can contribute rows. Reuse the full register's coverage read.
		var issuedIds = !input.RowsOnly && workingRun == null
			? (await AsyncExecuter.ToListAsync(issuedIdsQuery)).ToHashSet() : null;
		if (issuedIds is { Count: 0 })
		{
			PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.StatusRead);
			return FullRegisterPage(input, new() { Month = canonicalMonth, EmployeeCount = eligibleIds.Distinct().Count() },
				0, [], null, false);
		}
		var monthSnapshots = (await snapshots.GetQueryableAsync()).Where(x => x.MonthYear == internalMonth);
		var lockedSnapshots = monthSnapshots.Where(x => x.IsLocked && issuedIdsQuery.Contains(x.EmployeeId));
		var finalized = lockedSnapshots;
		var legacyIssued =
			from slip in issuedSlips
			join staff in scopedStaff on slip.EmployeeId equals staff.Id
			where !lockedSnapshots.Any(x => x.EmployeeId == slip.EmployeeId)
			select new
			{
				slip.Id, slip.EmployeeId, EmployeeName = ((staff.FirstName ?? "") + " " + (staff.LastName ?? "")).Trim(),
				Code = staff.EmployeeCode ?? "", slip.PayableDays, slip.NetSalary, slip.TotalDeduction, slip.Status
			};
		var working = (await employees.GetQueryableAsync()).Where(x => workingRun != null && x.RunId == workingRun.Id
			&& scopedIds.Contains(x.EmployeeId) && !issuedIdsQuery.Contains(x.EmployeeId));
		var allWorking = working;
		var issueCode = input.IssueCode?.Trim();
		if (!string.IsNullOrEmpty(issueCode))
		{
			working = working.Where(x => Enumerable.Contains(x.RegisterIssueCodes, issueCode));
			finalized = finalized.Where(x => Enumerable.Contains(x.RegisterIssueCodes, issueCode));
		}
		var blockingCodes = PayrollLockPreconditionGuard.BlockingIssueCodes.ToArray();
		switch (input.IssueClass)
		{
			case "CLEAN":
				working = working.Where(x => !x.RegisterIssueCodes.Any());
				finalized = finalized.Where(x => !x.RegisterIssueCodes.Any());
				break;
			case "CRITICAL":
				working = working.Where(x => x.RegisterIssueCodes.Intersect(blockingCodes).Any());
				finalized = finalized.Where(x => x.RegisterIssueCodes.Intersect(blockingCodes).Any());
				break;
			case "HAS_ISSUES":
				working = working.Where(x => x.RegisterIssueCodes.Any() && !x.RegisterIssueCodes.Intersect(blockingCodes).Any());
				finalized = finalized.Where(x => x.RegisterIssueCodes.Any() && !x.RegisterIssueCodes.Intersect(blockingCodes).Any());
				break;
		}
		if (!string.IsNullOrEmpty(issueCode) || input.IssueClass is "CRITICAL" or "HAS_ISSUES")
			legacyIssued = legacyIssued.Where(_ => false);
		var reviewQuery = (await runReviews.GetQueryableAsync()).Where(x => workingRun != null && x.PreviewRunId == workingRun.Id);
		var activeClaims = (await claims.GetQueryableAsync()).Where(x => x.Month == canonicalMonth && x.SubmissionId.HasValue);
		var batches = await submissions.GetQueryableAsync();
		var submittedQuery = activeClaims.Where(x => batches.Any(batch => batch.Id == x.SubmissionId && batch.StageId == null));
		var displayRows = working.Select(x => new
			{
				x.EmployeeId, x.EmployeeName, Code = x.EmployeeCode, x.PayableDays, x.NetPay, x.NetPayDelta, Source = 0,
				State = submittedQuery.Any(claim => claim.EmployeeId == x.EmployeeId) ? "SUBMITTED" :
					reviewQuery.Any(review => review.EmployeeId == x.EmployeeId) ? "REVIEWED" : "PENDING"
			})
			.Concat(finalized.Select(x => new
			{
				x.EmployeeId, x.EmployeeName, Code = x.EmployeeIdentifier, PayableDays = (decimal?) x.PayableDays,
				NetPay = (decimal?) x.NetPay, x.NetPayDelta, Source = 1, State = "LOCKED"
			}))
			.Concat(legacyIssued.Select(x => new
			{
				x.EmployeeId, x.EmployeeName, x.Code, x.PayableDays,
				NetPay = (decimal?) x.NetSalary, NetPayDelta = (decimal?) null, Source = 2, State = "LOCKED"
			}));
		var search = input.Search?.Trim().ToLowerInvariant();
		if (!string.IsNullOrEmpty(search))
			displayRows = displayRows.Where(x => x.EmployeeName.ToLower().Contains(search) || x.Code.ToLower().Contains(search));
		if (input.ReviewState != null)
			displayRows = displayRows.Where(x => x.State == input.ReviewState);
		var ordered = (input.Sort, input.Descending) switch
		{
			("payableDays", true) => displayRows.OrderBy(x => x.PayableDays == null).ThenByDescending(x => x.PayableDays),
			("payableDays", false) => displayRows.OrderBy(x => x.PayableDays == null).ThenBy(x => x.PayableDays),
			("netPay", true) => displayRows.OrderBy(x => x.NetPay == null).ThenByDescending(x => x.NetPay),
			("netPay", false) => displayRows.OrderBy(x => x.NetPay == null).ThenBy(x => x.NetPay),
			("netPayDelta", true) => displayRows.OrderBy(x => x.NetPayDelta == null).ThenByDescending(x => x.NetPayDelta),
			("netPayDelta", false) => displayRows.OrderBy(x => x.NetPayDelta == null).ThenBy(x => x.NetPayDelta),
			(_, true) => displayRows.OrderByDescending(x => x.EmployeeName),
			_ => displayRows.OrderBy(x => x.EmployeeName)
		};
		var page = ordered.ThenBy(x => x.EmployeeId)
			.Skip(checked(input.Page * input.PageSize)).Take(input.PageSize);
		if (input.RowsOnly)
		{
			var result = new RunPayrollResponse
			{
				PreviewRunId = workingRun?.Id,
				CurrentPage = input.Page,
				PageSize = input.PageSize,
				RegisterRows = await AsyncExecuter.ToListAsync(page.Select(x => new PayrollRegisterRowDto
				{
					EmployeeId = x.EmployeeId,
					EmployeeName = x.EmployeeName,
					EmployeeIdentifier = x.Code,
					PayableDays = x.Source == 2 ? null : x.PayableDays,
					NetPay = x.NetPay,
					IsLocked = x.Source != 0
				}))
			};
			PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.PageRead);
			return result;
		}

		var count = await AsyncExecuter.CountAsync(displayRows);
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.CountRead);
		var pageRows = await AsyncExecuter.ToListAsync(page.Select(x => new { x.EmployeeId, x.Source }));
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.PageRead);
		issuedIds ??= (await AsyncExecuter.ToListAsync(issuedIdsQuery)).ToHashSet();
		var workingIds = pageRows.Where(x => x.Source == 0).Select(x => x.EmployeeId).ToArray();
		var finalizedIds = pageRows.Where(x => x.Source == 1).Select(x => x.EmployeeId).ToArray();
		var legacyIds = pageRows.Where(x => x.Source == 2).Select(x => x.EmployeeId).ToArray();

		var workingRows = workingIds.Length == 0 ? [] : await AsyncExecuter.ToListAsync(
			working.Where(x => Enumerable.Contains(workingIds, x.EmployeeId)));
		var pageReviews = workingIds.Length == 0 ? [] : (await AsyncExecuter.ToListAsync(
			reviewQuery.Where(x => Enumerable.Contains(workingIds, x.EmployeeId))))
			.ToDictionary(x => x.EmployeeId);
		var pageClaims = workingIds.Length == 0 ? [] : (await AsyncExecuter.ToListAsync(
			from claim in activeClaims
			join batch in batches on claim.SubmissionId equals (Guid?)batch.Id
			where Enumerable.Contains(workingIds, claim.EmployeeId)
			select new { claim.EmployeeId, SectionReview = batch.StageId.HasValue }))
			.ToDictionary(claim => claim.EmployeeId, claim => claim.SectionReview);
		var items = finalizedIds.Length == 0 ? new Dictionary<Guid, RunPayrollItem>()
			: (await AsyncExecuter.ToListAsync(finalized.Where(x => Enumerable.Contains(finalizedIds, x.EmployeeId))))
				.ToDictionary(x => x.EmployeeId, PayrollRunProjection.ToItem);
		var legacyRows = legacyIds.Length == 0 ? [] : await AsyncExecuter.ToListAsync(
			legacyIssued.Where(x => Enumerable.Contains(legacyIds, x.EmployeeId)));
		if (legacyRows.Count > 0)
		{
			var factsBySlip = await ReadCurrentRegisterFactsAsync(legacyRows.Select(x => x.Id).ToList());
			foreach (var row in legacyRows)
			{
				var facts = factsBySlip.GetValueOrDefault(row.Id);
				items.Add(row.EmployeeId, new RunPayrollItem
				{
					EmployeeId = row.EmployeeId, EmployeeName = facts?.EmployeeName ?? row.EmployeeName,
					EmployeeIdentifier = facts?.EmployeeCode ?? row.Code, IsLocked = true, ReviewStatus = ReviewStatuses.Locked,
					IsIssuedWithoutRegisterDetails = facts?.FullGrossSalary == null || facts.PayableDays == null || facts.PayrollBasisDays == null,
					FullGrossSalary = (double) (facts?.FullGrossSalary ?? 0m),
					GrossSalary = (double) (facts?.GrossSalary ?? 0m), NetPay = (double) row.NetSalary, TotalDeduction = (double) row.TotalDeduction,
					PayableDays = (double) (facts?.PayableDays ?? 0m), TotalWorkingDays = (double) (facts?.PayrollBasisDays ?? 0m)
				});
			}
		}
		AppendWorkingRegisterRows(items, workingRows, pageReviews, pageClaims);
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.DetailsRead);

		var isCurrent = workingRun is { HasCurrentCalculationVersion: true }
			&& workingRun.InputRevision == await revisions.ReadAsync();
		var summary = workingRun?.SummaryJson is { } json
			? JsonSerializer.Deserialize<RunPayrollReadinessSummary>(json)!
			: new RunPayrollReadinessSummary { Month = canonicalMonth };
		summary.EmployeeCount = eligibleIds.Union(issuedIds).Count();
		summary.LockedCount = issuedIds.Count;
		summary.ReviewedCount = workingRun == null ? 0 :
			await AsyncExecuter.CountAsync(reviewQuery.Where(x => allWorking.Any(row => row.EmployeeId == x.EmployeeId)));
		summary.CanLock = isCurrent && summary.BlockingIssues.Count == 0 && summary.ReviewedCount > 0;
		await LazyServiceProvider.LazyGetRequiredService<PayrollDocumentSchoolService>().ApplyReadinessAsync(summary);
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.StatusRead);
		return FullRegisterPage(input, summary, count, pageRows.Select(x => x.EmployeeId)
			.Where(items.ContainsKey).Select(id => items[id]).ToList(), workingRun?.Id, isCurrent);
	}
}
