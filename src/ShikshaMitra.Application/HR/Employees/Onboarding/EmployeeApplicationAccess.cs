using System.Threading.Tasks;
using System;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Employees.Onboarding;

public class EmployeeApplicationAccess(
	IRepository<EmployeeApplication, Guid> applicationRepository,
	ICurrentUser user,
	ICurrentTenant tenant,
	HrUserScopeAccessService scopes,
	IPayrollInputRevisionStore payrollFence) : ITransientDependency
{
	// A proposed work assignment cannot establish a candidate's academic access boundary.
	internal async Task<Guid> RequireSchoolScopeAsync()
	{
		if (tenant.Id is not Guid school || user.Id is not Guid actor)
			throw new AbpAuthorizationException();
		var scope = await scopes.GetUserScopeAsync(actor);
		if (scope.TenantId != school || !HrUserScopeAccess.HasHrWideAccess(scope))
			throw new AbpAuthorizationException();
		return school;
	}

	internal async Task<EmployeeApplication> GetApplicationAsync(Guid id, bool forFinalization = false)
	{
		var school = await RequireSchoolScopeAsync();
		if (forFinalization) await payrollFence.LockAsync();
		return await applicationRepository.GetAsync(x => x.Id == id && x.TenantId == school)
			?? throw new EntityNotFoundException(typeof(EmployeeApplication), id);
	}
}
