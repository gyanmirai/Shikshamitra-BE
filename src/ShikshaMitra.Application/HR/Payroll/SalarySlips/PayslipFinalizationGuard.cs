using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public class PayslipFinalizationGuard(IRepository<PayrollRunReview, Guid> reviews,
	IRepository<PayrollPreviewRun, Guid> runs, PayrollPreviewReviewGuard guard,
	PayrollSubmissionEvidence evidence, IPayrollInputRevisionStore revisions) : ITransientDependency
{
	public async Task<PayrollRunItemSnapshot> RequireReviewedSnapshotAsync(SalarySlip slip)
	{
		if (slip.TenantId is not Guid tenantId) throw new BusinessException(HRErrorCodes.PayslipConflict);
		var review = await reviews.FindAsync(x => x.EmployeeId == slip.EmployeeId && x.MonthYear == slip.MonthYear);
		if (review?.PreviewRunId == null) throw new BusinessException(HRErrorCodes.PayrollReviewRequiredBeforeLock);
		var run = await runs.GetAsync(review.PreviewRunId.Value);
		await guard.EnsureCurrentAsync(run.Id, slip.MonthYear, run.AcademicYearId, [slip.EmployeeId]);
		await guard.EnsureReviewedAsync(run.Id, [slip.EmployeeId]);
		var verified = await evidence.ReadCurrentAsync(tenantId, run.Id, await revisions.ReadAsync(),
			slip.MonthYear, run.AcademicYearId, [slip.EmployeeId]);
		if (verified is not { Count: 1 }) throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		var snapshot = verified[0].Snapshot;
		var byEmployee = new Dictionary<Guid, PayrollRunItemSnapshot> { [slip.EmployeeId] = snapshot };
		PayrollLockPreconditionGuard.EnsureReviewed([slip.EmployeeId], byEmployee, slip.MonthYear);
		PayrollLockPreconditionGuard.EnsureNoBlockingSetupIssues([slip.EmployeeId], byEmployee, slip.MonthYear);
		return snapshot;
	}
}
