using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Payroll;

public class PayrollSelfActionGuard(IEmployeeRepository employees, ICurrentTenant tenant, ICurrentUser user)
	: ITransientDependency
{
	public Task EnsureIndependentAsync(Guid employeeId) => EnsureIndependentAsync([employeeId]);

	internal async Task EnsureIndependentAsync(IReadOnlyCollection<Guid> employeeIds)
	{
		if (tenant.Id is not { } school || school == Guid.Empty || user.Id is not { } actor || actor == Guid.Empty)
			throw new AbpAuthorizationException();

		// Reject the whole selection, including any other employee records linked to the same login.
		var ids = employeeIds.Distinct().ToArray();
		if (await employees.AnyAsync(x => x.TenantId == school && x.UserId == actor && Enumerable.Contains(ids, x.Id)))
			throw new AbpAuthorizationException();
	}
}
