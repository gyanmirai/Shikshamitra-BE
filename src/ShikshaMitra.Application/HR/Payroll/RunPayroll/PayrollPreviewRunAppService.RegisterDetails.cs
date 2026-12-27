using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollPreviewRunAppService
{
	private static void ValidateRegisterCriteria(PayrollRegisterInput input)
	{
		ValidatePage(input);
		if (input.Sort is not (null or "employeeName" or "payableDays" or "netPay" or "netPayDelta") ||
			input.ReviewState is not (null or "PENDING" or "REVIEWED" or "SUBMITTED" or "LOCKED") ||
			input.IssueClass is not (null or "CLEAN" or "CRITICAL" or "HAS_ISSUES"))
			throw new BusinessException("PAYROLL_REGISTER_CRITERIA_INVALID");
	}

	private async Task<(PayrollPreviewRun? WorkingRun, PayrollPreviewLookupDto? Lookup)> ReadRegisterRunsAsync(
		PayrollRegisterInput input, IOrderedQueryable<PayrollPreviewRun> scopedRuns)
	{
		// A pending or failed preview can be newer than the successful run displayed in the register.
		// Use the same authorized month and eligibility fingerprint for both decisions.
		var includePreview = input.IncludePreview && !input.RowsOnly;
		var latest = includePreview ? await AsyncExecuter.FirstOrDefaultAsync(scopedRuns) : null;
		var workingRun = includePreview && (latest == null || latest.Status == "SUCCEEDED")
			? latest
			: await AsyncExecuter.FirstOrDefaultAsync(scopedRuns.Where(x => x.Status == "SUCCEEDED"));
		var lookup = includePreview ? new PayrollPreviewLookupDto
		{
			CurrentRun = latest == null ? null : await ReadStatusAsync(latest)
		} : null;
		return (workingRun, lookup);
	}

	private static RunPayrollResponse FullRegisterPage(PayrollRegisterInput input, RunPayrollReadinessSummary summary,
		int count, List<RunPayrollItem> items, Guid? previewRunId, bool isCurrent, PayrollPreviewLookupDto? lookup)
	{
		return new RunPayrollResponse
		{
			PreviewLookup = lookup,
			PreviewRunId = previewRunId,
			IsCurrent = isCurrent,
			IsGenerated = summary.EmployeeCount > 0 && summary.LockedCount == summary.EmployeeCount,
			TotalCount = count,
			CurrentPage = input.Page,
			PageSize = input.PageSize,
			TotalPages = (int) Math.Ceiling((double) count / input.PageSize),
			Items = items,
			Readiness = summary
		};
	}

	private async Task<Dictionary<Guid, SalarySlipDto?>> ReadCurrentRegisterFactsAsync(List<Guid> slipIds)
	{
		var documents = LazyServiceProvider.LazyGetRequiredService<IRepository<PayslipDocument, Guid>>();
		var documentQuery = await documents.GetQueryableAsync();
		var currentDocuments = await AsyncExecuter.ToListAsync(documentQuery.Where(x => slipIds.Contains(x.SalarySlipId) &&
			!documentQuery.Any(other => other.SalarySlipId == x.SalarySlipId && other.Revision > x.Revision))
			.Select(x => new { x.SalarySlipId, x.FactsJson }));
		return currentDocuments.ToDictionary(x => x.SalarySlipId, x => JsonSerializer.Deserialize<SalarySlipDto>(x.FactsJson));
	}

	private static void AppendWorkingRegisterRows(
		Dictionary<Guid, RunPayrollItem> items, IReadOnlyList<PayrollPreviewEmployee> workingRows,
		IReadOnlyDictionary<Guid, PayrollRunReview> pageReviews, IReadOnlyDictionary<Guid, bool> pageClaims)
	{
		foreach (var row in workingRows)
		{
			var item = JsonSerializer.Deserialize<RunPayrollItem>(row.ItemJson)!;
			item.IsLocked = false;
			var hasClaim = pageClaims.TryGetValue(row.EmployeeId, out var awaitingSectionReview);
			item.IsSubmitted = hasClaim && !awaitingSectionReview;
			item.HasPendingSectionReview = hasClaim && awaitingSectionReview;
			item.ReviewStatus = ReviewStatuses.Pending;
			item.ReviewedAt = null;
			item.ReviewedByUserId = null;
			if (pageReviews.TryGetValue(row.EmployeeId, out var review))
			{
				item.ReviewStatus = ReviewStatuses.Reviewed;
				item.ReviewedAt = review.ReviewedAt;
				item.ReviewedByUserId = review.ReviewedByUserId;
			}
			items.Add(row.EmployeeId, item);
		}
	}
}
