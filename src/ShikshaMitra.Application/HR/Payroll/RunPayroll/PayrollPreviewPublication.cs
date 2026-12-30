using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Recalculate and publish one claimed attempt within the worker's calculation transaction.</summary>
public sealed class PayrollPreviewPublication(
	IRepository<PayrollPreviewRun, Guid> runs,
	IRepository<PayrollPreviewEmployee, Guid> results,
	ICurrentTenant tenant,
	IClock clock,
	IPayrollInputRevisionStore revisions,
	IAsyncQueryableExecuter executor,
	PayrollScopedEmployeeResolver scopeResolver,
	PayrollSnapshotRefresher refresher,
	PayrollRunSnapshotStore snapshots,
	PayrollPreviewOutcomes outcomes) : ITransientDependency
{
	internal async Task<PayrollPreviewRun> PublishAsync(PayrollPreviewRun run, Func<Task> checkLease)
	{
		var attempt = run.Attempts;
		var (year, month, internalMonth) = PayrollRunRules.ParseMonth(run.Month);
		var scoped = await scopeResolver.GetScopedPayrollEmployeesAsync(year, month, false);
		if (PayrollPreviewRunAppService.ScopeFingerprint(scoped.Select(x => x.Id)) != run.ScopeFingerprint)
			throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		if (await revisions.ReadMonthAsync(run.Month) != run.InputRevision) throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		await refresher.RefreshAsync(internalMonth, year, month, run.AcademicYearId, scoped, false,
			completed => outcomes.ReportProgressAsync(run.Id, attempt, completed),
			async () =>
			{
				if (await revisions.LockMonthAsync(run.Month) != run.InputRevision)
					throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
				// Query scalar state to avoid a tracked entity hiding concurrent invalidation.
				var state = await executor.FirstOrDefaultAsync((await runs.GetQueryableAsync())
					.Where(x => x.Id == run.Id).Select(x => new { x.Status, x.Attempts }));
				if (state?.Status != "RUNNING" || state.Attempts != run.Attempts)
					throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
			}, publishingRun: run);
		var ids = scoped.Select(x => x.Id).Distinct().ToArray();
		var persisted = (await snapshots.GetForEmployeesAsync(internalMonth, ids, trackChanges: false))
			.ToDictionary(row => row.EmployeeId);
		var items = persisted.Values.Select(PayrollRunProjection.ToItem).ToList();
		if (items.Count != ids.Length) throw new BusinessException(HRErrorCodes.PayrollPreviewFailed);
		await results.InsertManyAsync(items.Select(item => new PayrollPreviewEmployee(Guid.NewGuid(), tenant.Id,
			run.Id, item.EmployeeId, item.EmployeeName, item.EmployeeIdentifier, JsonSerializer.Serialize(item),
			(decimal) item.PayableDays, (decimal) item.NetPay, (decimal?) item.NetPayDelta, item.IssueCodes.ToArray(),
			persisted[item.EmployeeId].CorrectionBasisVersion,
			FrozenPayrollAttendanceBasis.SnapshotDigest(persisted[item.EmployeeId]))), autoSave: true);
		if (await revisions.LockMonthAsync(run.Month) != run.InputRevision) throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		await checkLease();
		var current = await runs.GetAsync(run.Id);
		if (current.Attempts != run.Attempts || current.Status != "RUNNING") throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		current.RecordReviewResets(run.ReviewResetEmployeeIds);
		current.Complete(JsonSerializer.Serialize(PayrollReadinessProjector.BuildSummary(internalMonth, items, items.Any(x => x.IsLocked))), clock.Now);
		await runs.UpdateAsync(current, autoSave: true);
		return current;
	}
}
