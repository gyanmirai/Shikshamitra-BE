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
	private static readonly string[] DriverRoleNames = ["DRIVER", "BUS DRIVER", "SCHOOL BUS DRIVER", "TRANSPORT DRIVER"];
	private static readonly string[] ConductorRoleNames = ["CONDUCTOR", "BUS CONDUCTOR", "SCHOOL BUS CONDUCTOR", "TRANSPORT CONDUCTOR"];
	private static readonly string[] DirectoryRoleNames = [.. DriverRoleNames, .. ConductorRoleNames];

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
		var hrRoleNames = role == TransportStaffRole.Driver ? DriverRoleNames : ConductorRoleNames;
		return (await GetActiveEmployeesWithRolesAsync(hrRoleNames))
			.Where(employee => !attached.Any(item => item.EmployeeId == employee.Id));
	}

	internal async Task<IQueryable<TransportStaffDirectoryCandidate>> GetDirectoryCandidatesAsync() =>
		(await GetActiveEmployeesWithRolesAsync(DirectoryRoleNames)).Select(employee => new TransportStaffDirectoryCandidate
		{
			EmployeeId = employee.Id,
			Role = Enumerable.Contains(DriverRoleNames, employee.Role!.NormalizedName)
				? TransportStaffRole.Driver
				: TransportStaffRole.Conductor
		});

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

	private async Task<IQueryable<Employee>> GetActiveEmployeesWithRolesAsync(string[] roleNames) =>
		(await GetScopedEmployeesAsync()).Where(employee =>
			(employee.EmployeeStatusType == null || employee.EmployeeStatusType == EmployeeStatusType.Active) &&
			employee.Role != null && Enumerable.Contains(roleNames, employee.Role.NormalizedName));

	internal sealed class TransportStaffDirectoryCandidate
	{
		public Guid? EmployeeId { get; init; }
		public TransportStaffRole Role { get; init; }
	}
}
