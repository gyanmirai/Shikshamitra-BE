using System;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Reports;

public sealed record HrReportingWork(Guid RunId, Guid? TenantId, Guid AttemptId, bool IsTable, string? Format);

public interface IHrReportingQueue
{
	Task<bool> TryAdmitAsync(Guid? tenantId);
	Task ListenAsync(Action wake, CancellationToken token);
	Task<bool> TryDispatchAsync(Func<HrReportingWork, Task> execute);
}
