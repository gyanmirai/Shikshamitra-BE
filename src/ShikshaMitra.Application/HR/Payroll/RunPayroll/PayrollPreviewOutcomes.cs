using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Persist progress or recovery independently and report outcomes only after a successful commit.</summary>
public sealed class PayrollPreviewOutcomes(
	IRepository<PayrollPreviewRun, Guid> runs,
	IUnitOfWorkManager uows,
	IPayrollInputRevisionStore revisions,
	IBackgroundJobManager jobs,
	ICurrentTenant tenant,
	IClock clock,
	ILogger<PayrollPreviewBackgroundJob> logger) : ITransientDependency
{
	private static readonly Meter PreviewMeter = new("ShikshaMitra.HR.Payroll");
	private static readonly Histogram<double> WorkerDuration = PreviewMeter.CreateHistogram<double>(
		"payroll.preview.worker.duration", "s", "Worker time per committed payroll preview outcome, including requeues.");

	internal async Task ReportProgressAsync(Guid id, int attempt, int completed)
	{
		using var progress = uows.Begin(requiresNew: true, isTransactional: true);
		await revisions.LockAsync();
		var run = await runs.GetAsync(id);
		run.ReportProgress(attempt, completed);
		await runs.UpdateAsync(run, autoSave: true);
		await progress.CompleteAsync();
	}

	internal Task RequesterUnavailableAsync(Guid runId, long started) =>
		FinishFailedAttemptAsync(runId, null, HRErrorCodes.PayrollPreviewNotFound, started);

	internal Task RecoverAsync(Guid runId, int? ownedAttempt, Exception ex, Activity activity, long started)
	{
		if (ex is not BusinessException)
			TryLog(() => logger.LogError("Payroll preview raised {ExceptionType}, trace {TraceId}.",
				ex.GetType().Name, activity.TraceId.ToString()));
		var code = (ex as BusinessException)?.Code ?? HRErrorCodes.PayrollPreviewFailed;
		return FinishFailedAttemptAsync(runId, ownedAttempt, code, started);
	}

	private async Task FinishFailedAttemptAsync(Guid id, int? attempt, string code, long started)
	{
		using var failure = uows.Begin(requiresNew: true, isTransactional: true);
		await revisions.LockAsync();
		var run = await runs.GetAsync(id);
		// A late failure from an expired worker must never overwrite its replacement.
		if (run.IsTerminal || (attempt.HasValue ? run.Attempts != attempt.Value || run.Status != "RUNNING" : run.Status != "QUEUED"))
			return;
		if (attempt is { } owner && code != HRErrorCodes.PayrollPreviewNotFound && run.Attempts < PayrollPreviewAttempt.MaxAttempts)
		{
			run.Retry(owner, code);
			await runs.UpdateAsync(run, autoSave: true);
			await jobs.EnqueueAsync(new PayrollPreviewJobArgs { TenantId = tenant.Id, RunId = id }, delay: TimeSpan.FromSeconds(5));
		}
		else
		{
			run.Fail(code, clock.Now);
			await runs.UpdateAsync(run, autoSave: true);
		}
		await CommitOutcomeAsync(failure, run, started);
	}

	internal async Task CommitOutcomeAsync(IUnitOfWork unit, PayrollPreviewRun run, long started)
	{
		await unit.CompleteAsync();

		var level = run.Status switch
		{
			"FAILED" => LogLevel.Error,
			"QUEUED" => LogLevel.Warning,
			_ => LogLevel.Information
		};
		var category = run.ErrorCode switch
		{
			null => "NONE",
			HRErrorCodes.PayrollPreviewStale => "STALE",
			HRErrorCodes.PayrollPreviewNotFound => "UNAVAILABLE",
			_ => "PROCESSING"
		};
		var band = run.EmployeeCount switch
		{
			<= 50 => "0-50",
			<= 250 => "51-250",
			<= 1000 => "251-1000",
			_ => "1001+"
		};
		var elapsed = Stopwatch.GetElapsedTime(started);
		TryLog(() => WorkerDuration.Record(elapsed.TotalSeconds,
			new("status", run.Status), new("category", category), new("roster_band", band)));
		TryLog(() => logger.Log(level,
			"Payroll preview committed {PreviewStatus} ({PreviewCategory}), roster {RosterBand}, attempt {Attempt}, worker duration {ElapsedMs} ms.",
			run.Status, category, band, run.Attempts, elapsed.TotalMilliseconds));
	}

	private static void TryLog(Action write)
	{
		try
		{
			write();
		}
		catch (Exception)
		{
			// A broken log provider cannot undo a commit or prevent a retry. Do not call it recursively.
			Activity.Current?.AddEvent(new ActivityEvent("PayrollPreview.LogWriteFailed"));
		}
	}
}
