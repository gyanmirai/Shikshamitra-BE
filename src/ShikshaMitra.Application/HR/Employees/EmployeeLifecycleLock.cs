using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees;

public class EmployeeLifecycleLock(IEmployeeRepository employees, ICurrentTenant tenant,
	IAsyncQueryableExecuter queries, IUserScopeWriteLock scopes, IPayrollInputRevisionStore payroll)
	: ITransientDependency
{
	public async Task<Guid?> AcquireAsync(Guid employeeId)
	{
		// Academic scope replacement locks the login before it writes the school revision.
		// Read just the key so the employee is loaded fresh after both locks are held.
		var login = await queries.FirstOrDefaultAsync((await employees.GetQueryableAsync())
			.Where(x => x.Id == employeeId && x.TenantId == tenant.Id).Select(x => x.UserId));
		if (login.HasValue) await scopes.AcquireAsync([login.Value], CancellationToken.None);
		await payroll.LockAsync();
		return login;
	}

	public static void CheckLink(Employee employee, Guid? login)
	{
		if (employee.UserId != login) throw new BusinessException(HRErrorCodes.EmployeeAccountLinkInvalid);
	}
}
