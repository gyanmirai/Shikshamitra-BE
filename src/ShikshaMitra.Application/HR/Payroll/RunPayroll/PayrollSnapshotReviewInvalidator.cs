using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollSnapshotReviewInvalidator(
	IRepository<PayrollRunReview, Guid> payrollRunReviewRepository,
	IRepository<PayrollRunItemSnapshot, Guid> payrollRunItemSnapshotRepository,
	IAsyncQueryableExecuter asyncExecuter,
	IUnitOfWorkManager unitOfWorkManager, IRepository<ShikshaMitra.HR.Payroll.SalarySlips.SalarySlip, Guid> slips) : ITransientDependency
{
	internal Task InvalidateLeaveAsync(EmployeeLeave leave) =>
		InvalidateLeaveDaysAsync(leave.EmployeeId, leave.StartDateOnly, leave.EndDateOnly);

	internal Task InvalidateLeaveDaysAsync(Guid employeeId, DateOnly start, DateOnly end) =>
		InvalidateAsync([employeeId], start.ToString("yyyy-MM", CultureInfo.InvariantCulture), end.ToString("yyyy-MM", CultureInfo.InvariantCulture));

	internal Task InvalidateMonthAsync(IReadOnlyCollection<Guid> employeeIds, string month) =>
		InvalidateAsync(employeeIds, month, month);

	public Task InvalidateUnlockedForEmployeesAsync(IEnumerable<Guid> employeeIds) =>
		InvalidateAsync(employeeIds, null, null);

	private async Task InvalidateAsync(IEnumerable<Guid> employeeIds, string? first, string? last)
	{
		var employeeIdSet = employeeIds.Where(id => id != Guid.Empty).Distinct().ToHashSet();
		if (employeeIdSet.Count == 0)
		{
			return;
		}

		var snapshotQuery = await payrollRunItemSnapshotRepository.GetQueryableAsync();
		if (first != null && last != null)
			snapshotQuery = snapshotQuery.Where(x => string.Compare(x.MonthYear, first) >= 0 && string.Compare(x.MonthYear, last) <= 0);
		var issued = await slips.GetQueryableAsync();
		var snapshots = await asyncExecuter.ToListAsync(snapshotQuery.Where(x =>
			employeeIdSet.Contains(x.EmployeeId) &&
			!x.IsLocked && !issued.Any(slip => slip.EmployeeId == x.EmployeeId && slip.MonthYear == x.MonthYear &&
			(slip.Status == ShikshaMitra.HR.Payroll.SalarySlips.SalarySlipStatus.Finalized || slip.Status == ShikshaMitra.HR.Payroll.SalarySlips.SalarySlipStatus.Paid))));
		if (snapshots.Count == 0)
		{
			return;
		}

		var affectedKeys = snapshots
			.Select(x => (x.MonthYear, x.EmployeeId))
			.ToHashSet();
		var affectedMonths = affectedKeys.Select(x => x.MonthYear).Distinct().ToHashSet();

		var reviewQuery = await payrollRunReviewRepository.GetQueryableAsync();
		var candidateReviews = await asyncExecuter.ToListAsync(reviewQuery.Where(x =>
			affectedMonths.Contains(x.MonthYear) &&
			employeeIdSet.Contains(x.EmployeeId)));
		foreach (var review in candidateReviews.Where(review =>
			         affectedKeys.Contains((review.MonthYear, review.EmployeeId))))
		{
			await payrollRunReviewRepository.DeleteAsync(review, autoSave: false);
		}

		foreach (var snapshot in snapshots)
		{
			await payrollRunItemSnapshotRepository.DeleteAsync(snapshot, autoSave: false);
		}

		if (unitOfWorkManager.Current != null)
		{
			await unitOfWorkManager.Current.SaveChangesAsync();
		}
	}

	internal async Task ClearStaleReviewsAsync(PayrollSubmission batch, IReadOnlyCollection<Guid> ids)
	{
		var stale = await asyncExecuter.ToListAsync((await payrollRunReviewRepository.GetQueryableAsync())
			.Where(x => x.PreviewRunId == batch.SourceRunId && ids.Contains(x.EmployeeId)));
		var current = (await asyncExecuter.ToListAsync((await payrollRunItemSnapshotRepository.GetQueryableAsync())
			.Where(x => x.MonthYear == batch.Month && ids.Contains(x.EmployeeId) && !x.IsLocked))).ToDictionary(x => x.EmployeeId);
		foreach (var mark in stale)
		{
			if (current.TryGetValue(mark.EmployeeId, out var snapshot) && snapshot.ReviewedAt == mark.ReviewedAt &&
				snapshot.ReviewedByUserId == mark.ReviewedByUserId)
			{
				snapshot.MarkPending();
				await payrollRunItemSnapshotRepository.UpdateAsync(snapshot);
			}
			await payrollRunReviewRepository.DeleteAsync(mark);
		}
	}
}
