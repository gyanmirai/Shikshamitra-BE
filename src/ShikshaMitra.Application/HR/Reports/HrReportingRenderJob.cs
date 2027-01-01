using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Reports;

public class HrReportingRenderJobArgs
{
	public Guid RunId { get; set; }
	public Guid? TenantId { get; set; }
	public string Format { get; set; } = "excel";
}

public class HrReportingRenderJob(IRepository<HrReportRun, Guid> runs, IRepository<HrReportRunPage, Guid> pages,
	HrReportingAccess access, HrReportingCapturedAccess capturedAccess, IHrReportingRunLock runLock,
	IBlobContainer blobs, HrWorkbookFiles files, ICurrentTenant tenant, ICurrentPrincipalAccessor principal,
	IUnitOfWorkManager uows, IAsyncQueryableExecuter executor, IClock clock, ILogger<HrReportingRenderJob> logger)
	: AsyncBackgroundJob<HrReportingRenderJobArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(HrReportingRenderJobArgs args)
	{
		using var changeTenant = tenant.Change(args.TenantId);
		try
		{
			await HrReportingRetry.RunAsync(() => ProcessAsync(args), logger);
		}
		catch (Volo.Abp.Data.AbpDbConcurrencyException)
		{
			throw;
		}
		catch (Exception exception)
		{
			logger.LogError(exception, "HR report file {RunId} {Format} failed", args.RunId, args.Format);
			using var failed = uows.Begin(requiresNew: true, isTransactional: true);
			var run = await runs.FindAsync(args.RunId);
			if (run != null)
			{
				var message = exception is Volo.Abp.BusinessException business && business.Code == HRErrorCodes.ReportDesignInvalid
					? business.Data["errors"]?.ToString() : "The report file could not be prepared. Retry the download.";
				run.FailExport(args.Format, message);
				if (run.ExpiresAt <= clock.Now)
				{
					if (args.Format == "excel") await files.DeleteAsync(run);
					else await blobs.DeleteAsync(HrReportingWorkspaceAppService.BlobName(run, args.Format));
				}
				await runs.UpdateAsync(run, true);
			}
			await failed.CompleteAsync();
		}
	}

	private async Task ProcessAsync(HrReportingRenderJobArgs args)
	{
		using var uow = uows.Begin(requiresNew: true, isTransactional: true);
		await runLock.LockAsync(args.RunId, args.TenantId);
		var run = await runs.FindAsync(args.RunId);
		if (run == null || run.Status != "Completed" || run.ExpiresAt <= clock.Now || args.Format is not ("excel" or "pdf")) return;
		if (args.Format == "excel" ? run.ExcelReady : run.PdfReady) return;
		var actorPrincipal = await access.PrincipalAsync(run.OwnerUserId);
		using var actor = principal.Change(actorPrincipal);
		await access.EnsureExportAsync(run.OwnerUserId);
		await access.EnsureDesignAsync(JsonSerializer.Deserialize<HrReportDesignDto>(run.DefinitionJson, HrReportingEngine.Json)!, run.OwnerUserId);
		await capturedAccess.EnsureAsync(run);
		var result = JsonSerializer.Deserialize<HrReportingResult>(run.ResultJson, HrReportingEngine.Json)!;
		if (args.Format == "excel")
			await files.SaveAsync(run, result, HrReportingPages.WorkbookPagesAsync(run, pages, executor));
		else
		{
			HrReportingDocumentWriter.EnsurePdfSize(run.RowCount, result.Columns.Count);
			await foreach (var page in HrReportingPages.ReadAsync(run, pages, executor)) result.Rows.AddRange(page);
			var bytes = HrReportingDocumentWriter.Pdf(run, result);
			await blobs.SaveAsync(HrReportingWorkspaceAppService.BlobName(run, args.Format), bytes, overrideExisting: true);
		}
		if (run.ExpiresAt <= clock.Now) throw HrReportingEngine.Invalid("This result expired during file preparation. Generate a new report.");
		await access.EnsureExportAsync(run.OwnerUserId);
		run.AttachExport(args.Format); await runs.UpdateAsync(run, true); await uow.CompleteAsync();
	}
}
