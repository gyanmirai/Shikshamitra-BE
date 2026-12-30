using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.Employees;

public partial class EmployeeManager(
	HrSchoolClock schoolClock,
	EmployeeLookupReader employeeLookupReader,
	EmployeeCreationManager creationManager,
	EmployeeUserRoleManager userRoleManager,
	EmployeeFamilyInfoManager familyInfoManager) : DomainService
{
}
