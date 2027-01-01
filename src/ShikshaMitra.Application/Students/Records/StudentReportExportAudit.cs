using System;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Transport;
using Volo.Abp.Auditing;
using Volo.Abp.AuditLogging;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Users;

namespace ShikshaMitra.Students.Records;

public sealed class StudentReportExportAudit(IAuditLogInfoToAuditLogConverter converter, IAuditLogRepository logs,
	ICurrentTenant tenant, ICurrentUser user, IClock clock) : ITransientDependency
{
	internal Task GeneratedAsync(StudentRecordReportJob job, bool pdf) => WriteAsync(job, pdf, false);

	internal Task ReleasedAsync(StudentRecordReportJob job, bool pdf) => WriteAsync(job, pdf, true);

	private Task WriteAsync(StudentRecordReportJob job, bool pdf, bool release)
	{
		if (!tenant.Id.HasValue || job.TenantId != tenant.Id || job.RequestedBy != user.Id ||
			job.Status != "Completed" || job.RowCount is null or < 0)
			throw new AbpAuthorizationException();

		var service = job.ReportType.StartsWith(TransportReportWorkspaceConstants.JobPrefix, StringComparison.Ordinal)
			? "TransportReportExport" : "StudentReportExport";
		return RecordAsync(service, job.Id, job.ReportType, pdf ? "pdf" : "excel", job.RowCount.Value, release);
	}

	internal Task TransportCsvAsync(string reportKey, int rowCount) =>
		RecordAsync("TransportReportExport", null, reportKey, "csv", rowCount, true);

	private async Task RecordAsync(string service, Guid? jobId, string purpose, string format, int rowCount, bool release)
	{
		if (!tenant.Id.HasValue || !user.Id.HasValue) throw new AbpAuthorizationException();
		var now = clock.Now.ToUniversalTime();
		var entry = new AuditLogInfo
		{
			TenantId = tenant.Id, UserId = user.Id, ExecutionTime = now, HttpMethod = release ? "GET" : null
		};
		entry.Actions.Add(new AuditLogActionInfo
		{
			ServiceName = service, MethodName = release ? "Released" : "Generated",
			ExecutionTime = now,
			Parameters = JsonSerializer.Serialize(new
			{
				jobId, purpose, format, rowCount
			})
		});
		await logs.InsertAsync(await converter.ConvertAsync(entry), autoSave: true);
	}
}
