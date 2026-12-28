using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollPreviewRunAppService
{
	public virtual async Task<RunPayrollResponse> GetEmployeesAsync(Guid id, PayrollPreviewPageInput input)
	{
		ValidatePage(input);
		var run = await GetAuthorizedRunAsync(id);
		if (run.Status != "SUCCEEDED" && !(run.Status == "SUPERSEDED" && run.SummaryJson != null))
			throw new BusinessException(HRErrorCodes.PayrollPreviewNotReady);
		var allResults = (await employees.GetQueryableAsync()).Where(x => x.RunId == id);
		var query = allResults;
		var search = input.Search?.Trim().ToLowerInvariant();
		if (!string.IsNullOrEmpty(search)) query = query.Where(x => x.EmployeeName.ToLower().Contains(search) || x.EmployeeCode.ToLower().Contains(search));
		var count = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query.OrderBy(x => x.EmployeeName).ThenBy(x => x.EmployeeId)
			.Skip(checked(input.Page * input.PageSize)).Take(input.PageSize)
			.Select(x => new { x.EmployeeId, x.ItemJson }));
		var summary = JsonSerializer.Deserialize<RunPayrollReadinessSummary>(run.SummaryJson!)!;
		var (_, _, internalMonth) = PayrollRunRules.ParseMonth(run.Month);
		var snapshotQuery = (await snapshots.GetQueryableAsync()).Where(x => x.MonthYear == internalMonth && allResults.Any(result => result.EmployeeId == x.EmployeeId));
		var generationReviews = (await runReviews.GetQueryableAsync()).Where(x => x.PreviewRunId == id);
		// Totals cover the authorized run, including staff outside the current search and page.
		var totals = await AsyncExecuter.ToListAsync(snapshotQuery
			.Where(x => x.IsLocked || generationReviews.Any(review => review.EmployeeId == x.EmployeeId))
			.GroupBy(x => x.IsLocked)
			.Select(group => new { IsLocked = group.Key, Count = group.Count() }));
		summary.ReviewedCount = totals.FirstOrDefault(x => !x.IsLocked)?.Count ?? 0;
		summary.LockedCount = totals.FirstOrDefault(x => x.IsLocked)?.Count ?? 0;
		var pageIds = rows.Select(x => x.EmployeeId).ToList();
		var reviews = (await AsyncExecuter.ToListAsync(snapshotQuery.Where(x => pageIds.Contains(x.EmployeeId))
			.Select(x => new
			{
				x.EmployeeId, x.IsLocked, x.ReviewStatus, x.ReviewedAt, x.ReviewedByUserId,
				ShowReview = x.IsLocked || generationReviews.Any(review => review.EmployeeId == x.EmployeeId)
			})))
			.ToDictionary(x => x.EmployeeId);
		var items = rows.Select(x => JsonSerializer.Deserialize<RunPayrollItem>(x.ItemJson)!).ToList();
		foreach (var item in items)
		{
			if (!reviews.TryGetValue(item.EmployeeId, out var snapshot))
			{
				item.ReviewStatus = ReviewStatuses.Pending;
				item.ReviewedAt = null;
				item.ReviewedByUserId = null;
				continue;
			}
			item.ReviewStatus = snapshot.ShowReview ? snapshot.ReviewStatus : ReviewStatuses.Pending;
			item.ReviewedAt = snapshot.ShowReview ? snapshot.ReviewedAt : null;
			item.ReviewedByUserId = snapshot.ShowReview ? snapshot.ReviewedByUserId : null;
			item.IsLocked = snapshot.IsLocked;
		}
		var isCurrent = run.HasCurrentCalculationVersion && run.Status == "SUCCEEDED"
			&& run.InputRevision == await revisions.ReadMonthAsync(run.Month) && await IsLatestCompletedRunAsync(run);
		summary.CanLock = isCurrent && summary.BlockingIssues.Count == 0 && summary.ReviewedCount > 0;
		await LazyServiceProvider.LazyGetRequiredService<PayrollDocumentSchoolService>().ApplyReadinessAsync(summary);
		return new RunPayrollResponse
		{
			PreviewRunId = id,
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

	public virtual async Task<List<PayrollUndecidedLeaveDto>> GetUndecidedLeaveAsync(Guid id)
	{
		var run = await GetAuthorizedRunAsync(id);
		return await LazyServiceProvider.LazyGetRequiredService<PayrollUndecidedLeaveReader>()
			.ReadAsync(run.Month, (await employees.GetQueryableAsync()).Where(x => x.RunId == id));
	}

	private static void ValidatePage(PayrollPageInput input)
	{
		if (input.Page < 0 || input.PageSize is < 1 or > 100 || (long) input.Page * input.PageSize > int.MaxValue)
			throw new BusinessException(HRErrorCodes.PayrollInvalidPageSize);
	}
}
