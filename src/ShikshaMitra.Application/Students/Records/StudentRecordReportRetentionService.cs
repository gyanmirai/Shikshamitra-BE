using System;
using ShikshaMitra.Common;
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
	IUnitOfWorkManager units, ReportRetentionPolicy policy, ILogger<StudentRecordReportRetentionService> logger) : ITransientDependency
{
	public async Task PurgeAsync(DateTimeOffset now)
	{
		var school = tenant.Id;
		var mode = policy.ForSchool(school);
		if (mode == ReportCleanupMode.Preserve) return;
		var includeTransport = mode == ReportCleanupMode.IncludeTransport;
		Guid[] ids;
		using (var read = units.Begin(requiresNew: true, isTransactional: false))
		{
			ids = (await executor.ToListAsync((await jobs.GetQueryableAsync()).Where(row => row.TenantId == school &&
				row.Status == "Completed" && row.ExpiresAt <= now && row.BlobName != null &&
				(includeTransport || !row.ReportType.StartsWith(TransportReportWorkspaceConstants.JobPrefix)))
				.OrderBy(row => row.ExpiresAt).ThenBy(row => row.Id).Take(100).Select(row => row.Id))).ToArray();
			await read.CompleteAsync();
		}
		foreach (var id in ids)
		{
			try
			{
				using var work = units.Begin(requiresNew: true, isTransactional: true);
				var job = await jobs.GetAsync(row => row.Id == id && row.TenantId == school);
				if (job.Status != "Completed" || job.ExpiresAt > now || job.BlobName == null) continue;
				var transport = job.ReportType.StartsWith(TransportReportWorkspaceConstants.JobPrefix, StringComparison.Ordinal);
				var current = policy.ForSchool(school);
				if (current == ReportCleanupMode.Preserve || tenant.Id != school) return;
				if (transport)
				{
					if (current != ReportCleanupMode.IncludeTransport) continue;
					var prefix = $"transport-reports/{school:N}/{job.RequestedBy:N}/{job.Id:N}-{job.GenerationId:N}";
					if (job.GenerationId == null || (job.BlobName != prefix + ".pdf" && job.BlobName != prefix + ".xlsx"))
						throw new InvalidOperationException("Unexpected transport report storage path.");
				}
				await blobs.DeleteAsync(job.BlobName + ".scope.json");
				if (!transport) await blobs.DeleteAsync(StudentListReportExportScopeGuard.ScopeBlobName(job.BlobName));
				await blobs.DeleteAsync(job.BlobName);
				job.ReleaseExpiredFile(now);
				await jobs.UpdateAsync(job);
				await work.CompleteAsync();
			}
			catch (Exception error) { logger.LogWarning(error, "Expired Student report {JobId} cleanup failed; retry on the next cycle.", id); }
		}
	}
}
