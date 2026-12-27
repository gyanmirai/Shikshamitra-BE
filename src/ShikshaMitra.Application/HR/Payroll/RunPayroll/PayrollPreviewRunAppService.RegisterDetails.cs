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
		if ((input.RowsOnly && input.Compact) || input.EmployeeId == Guid.Empty ||
			input.Sort is not (null or "employeeName" or "payableDays" or "netPay" or "netPayDelta") ||
			input.ReviewState is not (null or "PENDING" or "REVIEWED" or "SUBMITTED" or "LOCKED" or "RECHECK" or "READY" or "BLOCKED") ||
			input.IssueClass is not (null or "CLEAN" or "CRITICAL" or "HAS_ISSUES"))
			throw new BusinessException("PAYROLL_REGISTER_CRITERIA_INVALID");
	}

	private static RunPayrollResponse FullRegisterPage(PayrollRegisterInput input, RunPayrollReadinessSummary summary,
		int count, List<RunPayrollItem> items, Guid? previewRunId, bool isCurrent, PayrollPreviewStatusDto? latest)
	{
		return new RunPayrollResponse
		{
			PreviewRunId = previewRunId,
			PreviewLookup = input.IncludePreview ? new PayrollPreviewLookupDto { CurrentRun = latest } : null,
			IsCurrent = isCurrent,
			IsGenerated = summary.EmployeeCount > 0 && summary.LockedCount == summary.EmployeeCount,
			TotalCount = count,
			CurrentPage = input.Page,
			PageSize = input.PageSize,
			TotalPages = (int) Math.Ceiling((double) count / input.PageSize),
			Items = input.Compact ? [] : items,
			RegisterItems = input.Compact ? items.Select(row => new PayrollRegisterItemDto(
				row.EmployeeId, row.EmployeeName, row.EmployeeIdentifier, row.IsTeaching,
				row.TotalWorkingDays, row.PayableDays, row.FullGrossSalary, row.GrossSalary,
				row.AdditionalEarnings, row.TotalEarnings, row.TotalDeduction, row.NetPay,
				row.PreviousMonthNetPay, row.NetPayDelta, row.NetPayDeltaPercent, row.IssueCodes,
				row.ReviewStatus, row.IsLocked, row.IsSubmitted, row.HasPendingSectionReview,
				row.IsIssuedWithoutRegisterDetails, row.PayrollAdjustments is { Count: > 0 })).ToList() : null,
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
