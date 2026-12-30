using System.Linq;
using System.Threading.Tasks;
using System;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Payroll.Compensation;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp;

namespace ShikshaMitra.HR.Employees.Onboarding;

public class EmployeeFinalizationReceipt(
	IRepository<EmployeeCompensationRevision, Guid> compensationRepository,
	IEmployeeRepository employeeRepository,
	EmployeePersonalInfoProjection personalInfoProjection,
	EmployeeActivationReadinessService activationReadiness) : ITransientDependency
{
	internal async Task<EmployeeApplicationFinalizeResultDto> ReadAsync(EmployeeApplication application,
		Guid finalizedEmployeeId, string salaryRequestKey)
	{
		if (!await compensationRepository.AnyAsync(x => x.EmployeeId == finalizedEmployeeId && x.IdempotencyKey == salaryRequestKey))
			throw new BusinessException(HRErrorCodes.EmployeeApplicationAlreadyFinalized);
		return new EmployeeApplicationFinalizeResultDto
		{
			Application = EmployeeApplicationProjection.ToDto(application),
			Employee = await personalInfoProjection.ToPersonalInfoDtoAsync(await employeeRepository.GetAsync(finalizedEmployeeId)),
			ActivationReadiness = await activationReadiness.GetAsync(finalizedEmployeeId)
		};
	}
}
