using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportStaffEnrollmentAccess(
	IRepository<TransportStaff, Guid> staff,
	IEmployeeRepository employees,
	IRepository<EducationMedium, Guid> media,
	StudentScopeAccessService studentScope,
	IUserScopeAccessService userScope,
	HrEmployeeScopeQueryService hrEmployees,
	ICurrentTenant currentTenant,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	public async Task EnsureMediumAsync(Guid mediumId, string operation)
	{
		if (currentTenant.Id is not { } tenantId ||
			!await media.AnyAsync(medium => medium.Id == mediumId && medium.TenantId == tenantId))
			throw new EntityNotFoundException(typeof(EducationMedium), mediumId);
		await studentScope.EnsureCanAccessMediumAsync(mediumId, operation);
	}

	public async Task<TransportStaff> RequireStaffAsync(Guid staffId, Guid mediumId)
	{
		var tenantId = currentTenant.Id;
		var query = await staff.GetQueryableAsync();
		return await queries.FirstOrDefaultAsync(query.Where(item =>
			item.Id == staffId && item.AcademicMediumId == mediumId && item.TenantId == tenantId))
			?? throw new EntityNotFoundException(typeof(TransportStaff), staffId);
	}

	public async Task<IQueryable<Employee>> GetCandidatesAsync(
		Guid mediumId, TransportStaffRole role, Guid? existingStaffId)
	{
		var tenantId = currentTenant.Id;
		var attached = (await staff.GetQueryableAsync()).Where(item => item.TenantId == tenantId &&
			item.AcademicMediumId == mediumId && item.Role == role && item.Id != existingStaffId);
		var hrRoleNames = role == TransportStaffRole.Driver
			? new[] { "DRIVER", "BUS DRIVER", "SCHOOL BUS DRIVER", "TRANSPORT DRIVER" }
			: new[] { "CONDUCTOR", "BUS CONDUCTOR", "SCHOOL BUS CONDUCTOR", "TRANSPORT CONDUCTOR" };
		var scopedEmployees = await GetScopedEmployeesAsync();
		return scopedEmployees.Where(employee =>
			(employee.EmployeeStatusType == null || employee.EmployeeStatusType == EmployeeStatusType.Active) &&
			employee.Role != null && hrRoleNames.Contains(employee.Role.NormalizedName) &&
			!attached.Any(item => item.EmployeeId == employee.Id));
	}

	public async Task<bool> CanAccessHrEmployeeAsync(Guid employeeId) =>
		await queries.AnyAsync((await GetScopedEmployeesAsync()).Where(employee => employee.Id == employeeId));

	public async Task EnsureCandidateAsync(Guid mediumId, Guid employeeId, TransportStaffRole role)
	{
		var tenantId = currentTenant.Id;
		var candidate = (await GetScopedEmployeesAsync()).Where(employee => employee.Id == employeeId);
		if (!await queries.AnyAsync(candidate))
			throw new AbpAuthorizationException();
		if (!await queries.AnyAsync(candidate.Where(employee =>
			employee.EmployeeStatusType == null || employee.EmployeeStatusType == EmployeeStatusType.Active)))
			throw new BusinessException(TransportErrorCodes.StaffEmployeeInactive);
		if (await staff.AnyAsync(item => item.TenantId == tenantId && item.AcademicMediumId == mediumId &&
			item.EmployeeId == employeeId && item.Role == role))
			throw new BusinessException(TransportErrorCodes.StaffAlreadyExists);
	}

	private async Task<IQueryable<Employee>> GetScopedEmployeesAsync()
	{
		var tenantId = currentTenant.Id;
		var scope = await userScope.GetCurrentUserScopeAsync();
		if (!tenantId.HasValue || scope.TenantId != tenantId || !HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope))
			return (await employees.GetQueryableAsync()).Where(_ => false);
		var query = await hrEmployees.BuildScopedEmployeeQueryAsync(scope);
		return query.Where(employee => employee.TenantId == tenantId);
	}
}
