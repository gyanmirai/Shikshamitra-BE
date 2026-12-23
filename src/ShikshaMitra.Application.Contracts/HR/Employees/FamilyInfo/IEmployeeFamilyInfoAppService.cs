using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Employees.FamilyInfo;

public interface IEmployeeFamilyInfoAppService : IApplicationService
{
	/// <summary>
	/// Gets the family information for an employee.
	/// </summary>
	/// <param name="employeeId">The employee ID.</param>
	/// <returns>The employee family information.</returns>
	/// <exception cref="Volo.Abp.Domain.Entities.EntityNotFoundException">
	/// Thrown when the employee is not found.
	/// </exception>
	Task<FamilyInfoResponse> GetAsync(Guid employeeId);

	/// <summary>Checks edit access and returns only the current tab version.</summary>
	Task<string> GetEditRevisionAsync(Guid employeeId);

	/// <summary>
	/// Creates or updates the family information for an employee (upsert).
	/// </summary>
	/// <param name="employeeId">The employee ID.</param>
	/// <param name="input">The family information to upsert.</param>
	/// <exception cref="Volo.Abp.Domain.Entities.EntityNotFoundException">
	/// Thrown when the employee is not found.
	/// </exception>
	Task UpsertAsync(Guid employeeId, FamilyInfoRequest input);
}
