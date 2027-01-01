using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollPreviewReviewGuard(PayrollPreviewRunAppService previews, IPayrollInputRevisionStore revisions,
	IRepository<PayrollRunReview, Guid> reviews, IRepository<PayrollPreviewEmployee, Guid> employees,
	PayrollRunSnapshotStore snapshots, PayrollSelfActionGuard selfActions, IAsyncQueryableExecuter queries) : ITransientDependency
{
	public async Task<Dictionary<Guid, PayrollRunItemSnapshot>> EnsureCurrentAsync(Guid previewRunId, string month, Guid? academicYearId, IReadOnlyCollection<Guid>? employeeIds)
	{
		if (previewRunId == Guid.Empty || employeeIds == null || employeeIds.Count == 0 || employeeIds.Any(x => x == Guid.Empty))
			throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		var (_, _, period) = PayrollRunRules.ParseMonth(month);
		var revision = await revisions.LockMonthAsync(period);
		var run = await previews.GetAuthorizedRunAsync(previewRunId);
		if (run.Month != period || run.AcademicYearId != academicYearId ||
			!run.HasCurrentCalculationVersion || run.Status != "SUCCEEDED" || revision != run.InputRevision ||
			!await previews.IsLatestCompletedRunAsync(run))
			throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		var ids = employeeIds.Distinct().ToList();
		List<PayrollPreviewEmployee> saved;
		using (employees.DisableTracking())
			saved = await employees.GetListAsync(x => x.RunId == previewRunId && ids.Contains(x.EmployeeId));
		if (saved.Count != ids.Count)
			throw new BusinessException(HRErrorCodes.PayrollPreviewNotFound);
		await selfActions.EnsureIndependentAsync(ids);
		var active = (await snapshots.GetForEmployeesAsync(run.Month, ids.ToArray())).ToDictionary(row => row.EmployeeId);
		if (saved.Any(row => !active.TryGetValue(row.EmployeeId, out var snapshot) ||
			!FrozenPayrollAttendanceBasis.MatchesPreview(row, snapshot, revision)))
			throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		return active;
	}

	public async Task EnsureReviewedAsync(Guid previewRunId, IReadOnlyCollection<Guid> employeeIds, Guid finalizer)
	{
		var run = await previews.GetAuthorizedRunAsync(previewRunId);
		if (!run.HasCurrentCalculationVersion)
			throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		var ids = employeeIds.Distinct().ToList();
		using (reviews.DisableTracking())
		{
			var rows = await queries.ToListAsync((await reviews.GetQueryableAsync())
				.Where(x => x.PreviewRunId == previewRunId && ids.Contains(x.EmployeeId))
				.Select(x => new { x.EmployeeId, x.ReviewedByUserId }));
			if (rows.Count != ids.Count || rows.Select(x => x.EmployeeId).Distinct().Count() != ids.Count ||
				rows.Any(x => x.ReviewedByUserId == Guid.Empty))
				throw new BusinessException(HRErrorCodes.PayrollReviewRequiredBeforeLock);
			if (finalizer == Guid.Empty || rows.Any(x => x.ReviewedByUserId == finalizer))
				throw new BusinessException(HRErrorCodes.PayrollIndependentFinalizerRequired);
		}
	}
}
