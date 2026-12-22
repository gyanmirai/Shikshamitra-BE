using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.BlobStoring;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Security.Encryption;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees.Onboarding;

[RemoteService(false)]
public partial class EmployeeApplicationAppService(
	IRepository<EmployeeApplication, Guid> applicationRepository,
	IEmployeeRepository employeeRepository,
	IEmployeeAdditionalDetailsRepository additionalDetailsRepository,
	EmployeeManager employeeManager,
	EmployeeDocumentManager employeeDocumentManager,
	EmployeePersonalInfoCreationWorkflow personalInfoCreationWorkflow,
	HrPolicyResolver policyResolver,
	IAcademicYearRepository academicYearRepository,
	IBlobContainer blobContainer,
	IDataFilter dataFilter,
	IUnitOfWorkManager unitOfWorkManager,
	IStringEncryptionService stringEncryptionService,
	IEmployeeOnboardingInvitationEmailService invitationEmailService,
	IEmployeeInvitationWriteLock invitationWriteLock,
	EmployeeOnboardingAcademicScopeAssigner academicScopeAssigner,
	ICompensationRevisionAppService compensationRevisions,
	IRepository<EmployeeCompensationRevision, Guid> compensationRepository,
	IPayrollInputRevisionStore payrollFence,
	EmployeePersonalInfoProjection personalInfoProjection,
	EmployeeActivationReadinessService activationReadiness,
	EmployeeWorkAssignmentValidator workAssignmentValidator)
	: ApplicationService, IEmployeeApplicationAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.View)]
	public async Task<PagedResultDto<EmployeeApplicationListItemDto>> GetListAsync(GetEmployeeApplicationListInput input)
	{
		var query = await applicationRepository.GetQueryableAsync();

		if (input.Status.HasValue)
		{
			query = query.Where(x => x.Status == input.Status.Value);
		}

		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			query = query.Where(x =>
				x.ApplicationNumber.ToLower().Contains(search) ||
				(x.FirstName != null && x.FirstName.ToLower().Contains(search)) ||
				(x.MiddleName != null && x.MiddleName.ToLower().Contains(search)) ||
				(x.LastName != null && x.LastName.ToLower().Contains(search)) ||
				(x.Email != null && x.Email.ToLower().Contains(search)) ||
				(x.MobileNo != null && x.MobileNo.ToLower().Contains(search)) ||
				(x.PositionAppliedFor != null && x.PositionAppliedFor.ToLower().Contains(search)));
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var applications = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(x => x.CreationTime).ThenBy(x => x.Id)
				.Skip(input.SkipCount)
				.Take(input.MaxResultCount)
				.Select(EmployeeApplicationListProjection.Item));

		return new PagedResultDto<EmployeeApplicationListItemDto>(
			totalCount,
			applications);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.View)]
	public async Task<EmployeeApplicationDto> GetAsync(Guid id)
	{
		var application = await GetApplicationAsync(id);
		var canShareLink = CurrentTenant.Id is Guid tenant && application.TenantId == tenant &&
			application.Status == EmployeeApplicationStatus.InvitationSent &&
			!application.SubmittedAt.HasValue && application.TokenExpiresAt > Clock.Now &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Edit);
		return EmployeeApplicationProjection.ToDto(application,
			canShareLink ? CreatePublicPathFromStoredToken(application) : null);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Edit)]
	public async Task<EmployeeApplicationDto> UpdateStatusAsync(Guid id, EmployeeApplicationStatusUpdateDto input)
	{
		var application = await GetApplicationAsync(id);
		application.ChangeStatus(input.Status, input.Reason);
		application = await applicationRepository.UpdateAsync(application, autoSave: true);
		return EmployeeApplicationProjection.ToDto(application);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Delete)]
	public async Task DeleteAsync(Guid id)
	{
		var application = await GetApplicationAsync(id);
		if (application.Status == EmployeeApplicationStatus.Finalized)
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationCannotDeleteFinalized);
		}

		await applicationRepository.DeleteAsync(application, autoSave: true);
	}

	private async Task<EmployeeApplication> GetApplicationAsync(Guid id)
	{
		return await applicationRepository.GetAsync(id)
			?? throw new EntityNotFoundException(typeof(EmployeeApplication), id);
	}
}
