using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Employees;

public interface IEmployeeFamilyMemberRepository : IRepository<EmployeeFamilyMember, Guid>
{
	Task<List<EmployeeFamilyMember>> GetByEmployeeIdAsync(Guid employeeId);

	Task<EmployeeFamilyMember?> GetByEmployeeIdAndRelationTypeAsync(Guid employeeId, FamilyRelationType relationType);

	Task DeleteByEmployeeIdAsync(Guid employeeId);
}
