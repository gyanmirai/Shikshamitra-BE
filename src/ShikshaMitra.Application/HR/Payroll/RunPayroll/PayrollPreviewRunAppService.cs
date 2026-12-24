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

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View)]
public partial class PayrollPreviewRunAppService(
	IRepository<PayrollPreviewRun, Guid> runs,
	IRepository<PayrollPreviewEmployee, Guid> employees,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots,
	IRepository<PayrollRunReview, Guid> runReviews,
	IRepository<PayrollEmployeeClaim, Guid> claims,
	IRepository<PayrollSubmission, Guid> submissions,
	PayrollMonthCoverageReader coverage,
	PayrollScopedEmployeeResolver scopeResolver,
	PayrollAcademicYearScopeResolver academicYearResolver,
	IPayrollInputRevisionStore revisions) : ApplicationService, IPayrollPreviewRunAppService
{
	private IRepository<PayrollCommandReceipt, Guid> Receipts =>
		LazyServiceProvider.LazyGetRequiredService<IRepository<PayrollCommandReceipt, Guid>>();

	[UnitOfWork(IsDisabled = true)]
	public virtual async Task<PayrollPreviewStatusDto> StartAsync(StartPayrollPreviewRequest request)
	{
		using var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		var (year, month, _) = PayrollRunRules.ParseMonth(request.Month);
		var canonicalMonth = $"{year:0000}-{month:00}";
		var academicYear = await academicYearResolver.ResolveAsync(request.AcademicYearId, year, month);
		var scopedIds = await scopeResolver.ReadScopedEligibleIdsAsync(year, month);
		var fingerprint = ScopeFingerprint(scopedIds);
		var revision = await revisions.LockMonthAsync(canonicalMonth);
		const string command = "start-preview";
		var actor = CurrentUser.Id!.Value;
		var requestFingerprint = PayrollSubmissionEvidence.Fingerprint(new { canonicalMonth, academicYear, fingerprint, request.Refresh });
		if (request.CommandKey.HasValue)
		{
			if (request.CommandKey == Guid.Empty) throw new BusinessException("PAYROLL_PREVIEW_COMMAND_INVALID");
			var receipt = await Receipts.FindAsync(x => x.ActorId == actor && x.Command == command && x.Key == request.CommandKey.Value);
			if (receipt != null)
			{
				if (receipt.Fingerprint != requestFingerprint) throw new BusinessException("PAYROLL_COMMAND_KEY_CONFLICT");
				return await ReadStatusAsync(await GetAuthorizedRunAsync(receipt.ResultId));
			}
		}
		async Task RecordAsync(PayrollPreviewRun run, bool reused)
		{
			if (request.CommandKey is { } key && CurrentTenant.Id is { } tenant)
				await Receipts.InsertAsync(new PayrollCommandReceipt(GuidGenerator.Create(), tenant, actor,
					command, key, requestFingerprint, run.Id, JsonSerializer.Serialize(new { Reused = reused })));
		}
		var latest = await AsyncExecuter.FirstOrDefaultAsync(await GetScopedRunsAsync(canonicalMonth, academicYear, fingerprint));
		if (latest != null && !latest.HasCurrentCalculationVersion && (latest.Status is "QUEUED" or "RUNNING"))
		{
			latest.Supersede(Clock.Now);
			await runs.UpdateAsync(latest);
		}
		if (latest != null && latest.HasCurrentCalculationVersion && ((latest.Status is "QUEUED" or "RUNNING") ||
			(!request.Refresh && latest.Status == "SUCCEEDED" && latest.InputRevision == revision)))
		{
			await RecordAsync(latest, reused: true);
			await uow.CompleteAsync();
			return ToStatus(latest, revision);
		}
		var run = new PayrollPreviewRun(GuidGenerator.Create(), CurrentTenant.Id, CurrentUser.Id!.Value,
			canonicalMonth, academicYear, fingerprint, scopedIds.Count, Clock.Now);
		await runs.InsertAsync(run, autoSave: true);
		var jobs = LazyServiceProvider.LazyGetRequiredService<IBackgroundJobManager>();
		await jobs.EnqueueAsync(new PayrollPreviewJobArgs { TenantId = CurrentTenant.Id, RunId = run.Id });
		await RecordAsync(run, reused: false);
		await uow.CompleteAsync();
		return ToStatus(run, revision);
	}

	public virtual async Task<PayrollPreviewLookupDto> GetCurrentAsync(PayrollPreviewMonthInput input)
	{
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.ServiceStarted);
		var (year, month, _) = PayrollRunRules.ParseMonth(input.Month);
		var academicYear = await academicYearResolver.ResolveAsync(input.AcademicYearId, year, month);
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.AcademicYearResolved);
		var scopedIds = await scopeResolver.ReadScopedEligibleIdsAsync(year, month);
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.StaffScopeResolved);
		var scopedRuns = await GetScopedRunsAsync($"{year:0000}-{month:00}", academicYear, ScopeFingerprint(scopedIds));
		var latest = await AsyncExecuter.FirstOrDefaultAsync(scopedRuns);
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.PreviewResolved);
		var result = new PayrollPreviewLookupDto
		{
			CurrentRun = latest == null ? null : await ReadStatusAsync(latest)
		};
		PayrollReadDiagnostics.Mark(PayrollReadCheckpoint.StatusRead);
		return result;
	}

	public virtual async Task<PayrollPreviewStatusDto> GetAsync(Guid id) =>
		await ReadStatusAsync(await GetAuthorizedRunAsync(id));

	private async Task<PayrollPreviewStatusDto> ReadStatusAsync(PayrollPreviewRun run)
	{
		var status = ToStatus(run, await revisions.ReadMonthAsync(run.Month));
		status.IsCurrent = status.IsCurrent && await IsLatestCompletedRunAsync(run);
		if (!run.HasCurrentCalculationVersion && status.Status is "QUEUED" or "RUNNING")
			status.Status = "SUPERSEDED";
		if (run.Status != "SUCCEEDED")
		{
			var scopedRuns = await GetScopedRunsAsync(run.Month, run.AcademicYearId, run.ScopeFingerprint);
			status.LastCompletedRunId = await AsyncExecuter.FirstOrDefaultAsync(scopedRuns
				.Where(x => x.Status == "SUCCEEDED").Select(x => (Guid?) x.Id));
		}
		return status;
	}

	private async Task<IOrderedQueryable<PayrollPreviewRun>> GetScopedRunsAsync(string month, Guid? academicYearId, string fingerprint) =>
		(await runs.GetQueryableAsync())
			.Where(x => x.Month == month && x.AcademicYearId == academicYearId && x.ScopeFingerprint == fingerprint)
			.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id);

	internal async Task<PayrollPreviewRun> GetAuthorizedRunAsync(Guid id)
	{
		var run = await runs.FindAsync(id) ?? throw new BusinessException(HRErrorCodes.PayrollPreviewNotFound);
		var (year, month, _) = PayrollRunRules.ParseMonth(run.Month);
		await academicYearResolver.ResolveAsync(run.AcademicYearId, year, month);
		var scopedIds = await scopeResolver.ReadScopedEligibleIdsAsync(year, month);
		if (run.ScopeFingerprint != ScopeFingerprint(scopedIds)) throw new BusinessException(HRErrorCodes.PayrollPreviewNotFound);
		return run;
	}

	internal static string ScopeFingerprint(System.Collections.Generic.IEnumerable<Guid> ids) =>
		Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", ids.OrderBy(x => x)))));

	internal async Task<bool> IsLatestCompletedRunAsync(PayrollPreviewRun run)
	{
		var query = await runs.GetQueryableAsync();
		var latestId = await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.Month == run.Month
			&& x.AcademicYearId == run.AcademicYearId && x.ScopeFingerprint == run.ScopeFingerprint
			&& x.InputRevision == run.InputRevision && x.Status == "SUCCEEDED")
			.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id).Select(x => x.Id));
		return latestId == run.Id;
	}

	internal static PayrollPreviewStatusDto ToStatus(PayrollPreviewRun run, Guid revision) => new()
	{
		Id = run.Id,
		Month = run.Month,
		AcademicYearId = run.AcademicYearId,
		Status = run.Status,
		EmployeeCount = run.EmployeeCount,
		CompletedEmployees = run.CompletedEmployees,
		IsCurrent = run.HasCurrentCalculationVersion && run.Status == "SUCCEEDED" && run.InputRevision == revision,
		CreatedAtUtc = run.CreatedAtUtc,
		StartedAtUtc = run.StartedAtUtc,
		CompletedAtUtc = run.CompletedAtUtc,
		ErrorCode = run.ErrorCode,
		ErrorMessage = run.ErrorCode == null ? null :
			run.ErrorCode == HRErrorCodes.PayrollPreviewStale ? "Payroll inputs changed during calculation. Refresh and review the new results."
			: "Payroll calculation could not finish. Retry the calculation or contact support with the run reference."
	};
}
