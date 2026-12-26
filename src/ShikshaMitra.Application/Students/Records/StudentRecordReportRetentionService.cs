using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Transport;
using Volo.Abp.BlobStoring;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Records;

public class StudentRecordReportRetentionService(IRepository<StudentRecordReportJob, Guid> jobs,
	IBlobContainer blobs, ICurrentTenant tenant, IAsyncQueryableExecuter executor,
	IUnitOfWorkManager units, ILogger<StudentRecordReportRetentionService> logger) : ITransientDependency
{
	public async Task PurgeAsync(DateTimeOffset now)
	{
		if (!tenant.Id.HasValue) return;
		Guid[] ids;
		using (var read = units.Begin(requiresNew: true, isTransactional: false))
		{
			ids = (await executor.ToListAsync((await jobs.GetQueryableAsync()).Where(row => row.TenantId == tenant.Id &&
				row.Status == "Completed" && row.ExpiresAt <= now && row.BlobName != null &&
				!row.ReportType.StartsWith(TransportReportWorkspaceConstants.JobPrefix))
				.OrderBy(row => row.ExpiresAt).ThenBy(row => row.Id).Take(100).Select(row => row.Id))).ToArray();
			await read.CompleteAsync();
		}
		foreach (var id in ids)
		{
			try
			{
				using var work = units.Begin(requiresNew: true, isTransactional: true);
				var job = await jobs.GetAsync(row => row.Id == id && row.TenantId == tenant.Id);
				if (job.Status != "Completed" || job.ExpiresAt > now || job.BlobName == null) continue;
				await blobs.DeleteAsync(job.BlobName + ".scope.json");
				await blobs.DeleteAsync(StudentListReportExportScopeGuard.ScopeBlobName(job.BlobName));
				await blobs.DeleteAsync(job.BlobName);
				job.ReleaseExpiredFile(now);
				await jobs.UpdateAsync(job);
				await work.CompleteAsync();
			}
			catch (Exception error) { logger.LogWarning(error, "Expired Student report {JobId} cleanup failed; retry on the next cycle.", id); }
		}
	}
}
