using System;
using System.Data;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.TenantManagement;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Reports;

public class HrReportingRunJobArgs
{
	public Guid RunId { get; set; }
	public Guid? TenantId { get; set; }
	public Guid AttemptId { get; set; }
}

public class HrReportingRunJob(IRepository<HrReportRun, Guid> runs, IRepository<HrReportRunPage, Guid> pages,
	HrReportingAccess access, HrReportingDataReader reader, IHrReportingRunLock runLock,
	HrReportExportScopeAuthorizationService scopeAuthorization, ICurrentTenant tenant, ICurrentPrincipalAccessor principal,
	IUnitOfWorkManager uows, IClock clock, IRepository<PayslipSettings, Guid> settings, ITenantRepository tenants,
	IAsyncQueryableExecuter executor, HrReportingRunCancellation cancellation, ILogger<HrReportingRunJob> logger,
	IHrReportPageWriter pageWriter)
	: AsyncBackgroundJob<HrReportingRunJobArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(HrReportingRunJobArgs args)
	{
		using var changeTenant = tenant.Change(args.TenantId);
		// A failure before the claim commits leaves the request queued. Let ABP redeliver its notification.
		var claimed = false;
		try
		{
			await HrReportingRetry.RunAsync(async () =>
			{
				using var claim = uows.Begin(requiresNew: true, isTransactional: true);
				await runLock.LockAsync(args.RunId, args.TenantId);
				var run = await runs.FindAsync(args.RunId);
				if (run == null || !run.Start(args.AttemptId, clock.Now)) return;
				await runs.UpdateAsync(run, true); await claim.CompleteAsync();
				claimed = true;
			}, logger);
			if (!claimed) return;
			await HrReportingRetry.RunAsync(() => ProcessAsync(args), logger);
		}
		catch (Exception exception) when (claimed)
		{
			logger.LogError(exception, "HR report run {RunId} failed", args.RunId);
			using var failed = uows.Begin(requiresNew: true, isTransactional: true);
			var run = await runs.FindAsync(args.RunId);
			if (run != null)
			{
				var message = exception is Volo.Abp.BusinessException business ? business.Code == HRErrorCodes.ReportPopulationTooLarge
					? "The report exceeds 500,000 source rows. Narrow the reporting period or staff selection."
					: business.Code == HRErrorCodes.ReportDesignInvalid ? business.Data["errors"]?.ToString() : null : null;
				run.Fail(args.AttemptId, message); await runs.UpdateAsync(run, true);
			}
			await failed.CompleteAsync();
		}
	}

	private async Task ProcessAsync(HrReportingRunJobArgs args)
	{
		using var read = uows.Begin(new AbpUnitOfWorkOptions { IsTransactional = true, IsolationLevel = IsolationLevel.RepeatableRead }, requiresNew: true);
		var current = await runs.GetAsync(args.RunId);
		if (current.Status != "Running" || current.AttemptId != args.AttemptId) return;
		using var actor = principal.Change(await access.PrincipalAsync(current.OwnerUserId));
		await access.EnsureAsync(current.DataSource, current.OwnerUserId);
		var d = JsonSerializer.Deserialize<HrReportDesignDto>(current.DefinitionJson, HrReportingEngine.Json)!;
		var p = JsonSerializer.Deserialize<HrReportParametersDto>(current.ParametersJson, HrReportingEngine.Json)!;
		await access.EnsureDesignAsync(d, current.OwnerUserId);
		var capturedScope = JsonSerializer.Deserialize<HrReportExportScopeSnapshot>(current.ScopeJson)!;
		await scopeAuthorization.EnsureRecipientCoversSnapshotAsync(capturedScope, current.OwnerUserId);
		await access.EnsureAuditScopeAsync(current, capturedScope, generating: true);
		var generationScope = new UserScopeContext { UserId = current.OwnerUserId, TenantId = current.TenantId, IsAdmin = capturedScope.HasTenantWideAccess, HasWildcardAcademicYear = capturedScope.HasTenantWideAccess, MediumStageIds = [.. capturedScope.MediumStageIds] };
		HrReportingResult result;
		int count;
		if (d.DataSource == "attendance" && d.Layout == "detail" && d.Sorts.Count == 0 && d.Chart is null or { Type: "none" })
		{
			// Each window is independent. Global sorts, charts and matrices still need the complete population.
			result = HrReportingEngine.Execute(d, p, []);
			var staff = new HashSet<Guid>();
			Task CheckAsync() => cancellation.EnsureActiveAsync(current);
			async IAsyncEnumerable<Dictionary<string, object?>> RowsAsync()
			{
				await foreach (var batch in reader.AttendanceBatchesAsync(p, generationScope, current.CapturedAt, p.TimeZone, CheckAsync))
				{
					if (batch.Count == 0) continue;
					result.Warnings.Clear();
					var part = HrReportingEngine.Execute(d, p, batch);
					foreach (var id in part.EmployeeIds)
						if (staff.Add(id)) result.EmployeeIds.Add(id);
					foreach (var (key, value) in part.Totals)
						if (value.HasValue) result.Totals[key] = (result.Totals[key] ?? 0) + value.Value;
					foreach (var row in part.Rows) yield return row;
				}
			}
			count = await HrReportingPages.StageAsync(current, RowsAsync(), pageWriter, CheckAsync);
		}
		else
		{
			var dataset = await reader.ReadAsync(d, p, generationScope, current.CapturedAt, p.TimeZone, () => cancellation.EnsureActiveAsync(current));
			await cancellation.EnsureActiveAsync(current);
			result = HrReportingEngine.Execute(d, p, dataset.Rows);
			result.Warnings.AddRange(dataset.Warnings);
			count = result.Rows.Count;
			foreach (var page in HrReportingEngine.CreatePages(current, result))
			{
				if (page.PageNumber % 25 == 0) await cancellation.EnsureActiveAsync(current);
				await pages.InsertAsync(page);
			}
			result.Rows = [];
		}
		await cancellation.EnsureActiveAsync(current);
		var presentation = await executor.FirstOrDefaultAsync(await settings.GetQueryableAsync());
		result.SchoolName = presentation?.SchoolName ?? (current.TenantId.HasValue ? (await tenants.GetAsync(current.TenantId.Value)).Name : "School");
		result.SchoolAddress = presentation?.SchoolAddress ?? "";
		current.Complete(args.AttemptId, count, JsonSerializer.Serialize(result, HrReportingEngine.Json));
		await runs.UpdateAsync(current, true); await read.CompleteAsync();
	}
}
