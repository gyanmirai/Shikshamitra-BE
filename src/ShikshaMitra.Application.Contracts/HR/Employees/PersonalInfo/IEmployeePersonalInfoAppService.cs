using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Employees.PersonalInfo;

public interface IEmployeePersonalInfoAppService : IApplicationService
{
	Task<EmployeePersonalInfoDto> CreateAsync(CreateEmployeePersonalInfoDto input);

	Task<EmployeePersonalInfoDto> CreateWithProfilePictureAsync(
		CreateEmployeePersonalInfoDto input,
		string profilePictureFileName,
		byte[] profilePictureContent);

	Task<EmployeePersonalInfoDto> GetAsync(Guid id);
	Task<EmployeePersonalInfoDto> UpdateAsync(Guid id, UpdateEmployeePersonalInfoDto input);

	Task<EmployeeDto> GetByUserIdAsync(Guid userId);

	Task<EmployeeDto> GetWithDetailsAsync(Guid id);

	Task<EmployeeDto> UpdateBankDetailsAsync(Guid employeeId, BankDetailsDto input);
}

