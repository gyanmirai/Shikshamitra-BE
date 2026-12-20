using System;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Employees;

public interface IEmployeeAdditionalDetailsRepository : IRepository<EmployeeAdditionalDetails, Guid>
{
	Task<EmployeeAdditionalDetails?> GetByEmployeeIdAsync(
		Guid employeeId,
		CancellationToken cancellationToken = default);

	Task<bool> ExistsForEmployeeAsync(
		Guid employeeId,
		CancellationToken cancellationToken = default);
}



