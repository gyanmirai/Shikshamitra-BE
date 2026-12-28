using System;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public interface IPayrollMonthLockStore
{
	Task<bool> TryAcquireAsync(Guid? tenantId, string monthYear, Guid ownerId, TimeSpan leaseDuration);
	Task<bool> TryRenewAsync(Guid? tenantId, string monthYear, Guid ownerId, TimeSpan leaseDuration);
	Task ReleaseAsync(Guid? tenantId, string monthYear, Guid ownerId);
}
