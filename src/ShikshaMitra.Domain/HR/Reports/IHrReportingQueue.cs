using System;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Reports;

public sealed record HrReportingWork(Guid RunId, Guid? TenantId, Guid AttemptId, bool IsTable, string? Format);

public interface IHrReportingQueue
{
	Task<bool> HasCapacityAsync(Guid? tenantId);
	Task<bool> TryDispatchAsync(Func<HrReportingWork, Task> execute);
}
