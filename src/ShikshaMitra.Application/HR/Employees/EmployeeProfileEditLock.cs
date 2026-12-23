using System;
using System.Threading.Tasks;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees;

public class EmployeeProfileEditLock(IStaffServiceBookWriteLock writeLock, ICurrentTenant tenant)
	: IEmployeeProfileEditLock, ITransientDependency
{
	// Use the same transaction-scoped employee lock as service-book updates.
	public Task AcquireAsync(Guid employeeId) =>
		writeLock.AcquireAsync(tenant.Id ?? throw new AbpAuthorizationException(), employeeId);
}
