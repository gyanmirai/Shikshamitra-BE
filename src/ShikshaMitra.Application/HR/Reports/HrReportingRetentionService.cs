using System;
using ShikshaMitra.Common;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.BlobStoring;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Reports;

public class HrReportingRetentionService(IRepository<HrReportRun, Guid> runs, IRepository<HrReportRunPage, Guid> pages,
	IRepository<HrReportExportJob, Guid> exports, IClock clock, IAsyncQueryableExecuter executor,
	IBlobContainer blobs, HrWorkbookFiles files, IUnitOfWorkManager uows, ICurrentTenant tenant, ReportRetentionPolicy policy) : ITransientDependency
{
	public async Task PurgeAsync()
	{
		var school = tenant.Id;
		if (policy.ForSchool(school) == ReportCleanupMode.Preserve) return;
		using var uow = uows.Begin(requiresNew: true, isTransactional: true);
		var now = clock.Now;
		var expiredFiles = await executor.ToListAsync((await exports.GetQueryableAsync())
			.Where(x => x.TenantId == school && x.Status == HrReportExportStatus.Completed && x.ExpiresAt <= now && x.BlobName != null)
			.OrderBy(x => x.ExpiresAt).ThenBy(x => x.Id).Take(100));
		var released = 0;
		foreach (var job in expiredFiles)
		{
			if (tenant.Id != school || policy.ForSchool(school) == ReportCleanupMode.Preserve) break;
			// A second worker can already have removed this immutable generation.
			await blobs.DeleteAsync(job.BlobName!);
			job.ReleaseExpiredFile(now);
			released++;
		}
		if (released > 0) await exports.UpdateManyAsync(expiredFiles.Take(released));
		var expired = await executor.ToListAsync((await runs.GetQueryableAsync()).Where(x => x.TenantId == school && x.ExpiresAt <= now && x.Status != "Expired").OrderBy(x => x.ExpiresAt).Take(100));
		foreach (var run in expired)
		{
			if (tenant.Id != school || policy.ForSchool(school) == ReportCleanupMode.Preserve) break;
			await files.DeleteAsync(run);
			await blobs.DeleteAsync(HrReportingWorkspaceAppService.BlobName(run, "pdf"));
			await pages.DeleteAsync(x => x.TenantId == school && x.RunId == run.Id);
			run.Expire(clock.Now); await runs.UpdateAsync(run);
		}
		await uow.CompleteAsync();
	}
}
