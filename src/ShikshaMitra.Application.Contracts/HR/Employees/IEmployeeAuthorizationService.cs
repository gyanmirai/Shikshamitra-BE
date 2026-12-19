using System;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Employees;

public interface IEmployeeAuthorizationService
{
	Task CheckEmployeeAccessAsync(Guid employeeId, bool requireOwnership = false);

	Task CheckEmployeeModifyAccessAsync(Guid employeeId);

	Task CheckEmployeeScopedPermissionAsync(Guid employeeId, string permission);

	Task CheckEmployeeScopeAccessAsync(Guid employeeId);
}
