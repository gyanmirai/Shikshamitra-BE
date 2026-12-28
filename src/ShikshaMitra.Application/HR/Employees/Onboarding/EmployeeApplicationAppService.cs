using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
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
	Lazy<IEmployeeRepository> employeeRepository,
	Lazy<IEmployeeAdditionalDetailsRepository> additionalDetailsRepository,
	Lazy<EmployeeManager> employeeManager,
	Lazy<EmployeeDocumentManager> employeeDocumentManager,
	Lazy<EmployeePersonalInfoCreationWorkflow> personalInfoCreationWorkflow,
	Lazy<HrPolicyResolver> policyResolver,
	Lazy<IAcademicYearRepository> academicYearRepository,
	IBlobContainer blobContainer,
	IDataFilter dataFilter,
	IUnitOfWorkManager unitOfWorkManager,
	IStringEncryptionService stringEncryptionService,
	Lazy<IEmployeeOnboardingInvitationEmailService> invitationEmailService,
	IEmployeeInvitationWriteLock invitationWriteLock,
	Lazy<EmployeeOnboardingAcademicScopeAssigner> academicScopeAssigner,
	Lazy<ICompensationRevisionAppService> compensationRevisions,
	Lazy<IRepository<EmployeeCompensationRevision, Guid>> compensationRepository,
	IPayrollInputRevisionStore payrollFence,
	Lazy<EmployeePersonalInfoProjection> personalInfoProjection,
	Lazy<EmployeeActivationReadinessService> activationReadiness,
	Lazy<EmployeeWorkAssignmentValidator> workAssignmentValidator,
	HrUserScopeAccessService scopes,
	Lazy<HrNotificationCapture> notifications)
	: ApplicationService, IEmployeeApplicationAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.View)]
	public async Task<PagedResultDto<EmployeeApplicationListItemDto>> GetListAsync(GetEmployeeApplicationListInput input)
	{
		var school = await RequireSchoolScopeAsync();
		var query = (await applicationRepository.GetQueryableAsync()).Where(x => x.TenantId == school);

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
		var table = input as EmployeeApplicationTableInput;
		if (table != null)
		{
			// Apply the same population limit as capture before narrowing by column criteria.
			if (totalCount > ShikshaMitra.HR.Reports.HrReportingEngine.MaximumPopulation)
				throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
			if (table.HasFilters)
			{
				query = table.Filter(query);
				totalCount = await AsyncExecuter.CountAsync(query);
			}
		}
		var ordered = table?.Order(query) ?? query.OrderByDescending(x => x.CreationTime).ThenBy(x => x.Id);
		var applications = await AsyncExecuter.ToListAsync(
			ordered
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

	// A proposed work assignment cannot establish a candidate's academic access boundary.
	private async Task<Guid> RequireSchoolScopeAsync()
	{
		if (CurrentTenant.Id is not Guid school || CurrentUser.Id is not Guid actor)
			throw new AbpAuthorizationException();
		var scope = await scopes.GetUserScopeAsync(actor);
		if (scope.TenantId != school || !HrUserScopeAccess.HasHrWideAccess(scope))
			throw new AbpAuthorizationException();
		return school;
	}

	private async Task<EmployeeApplication> GetApplicationAsync(Guid id, bool forFinalization = false)
	{
		var school = await RequireSchoolScopeAsync();
		if (forFinalization) await payrollFence.LockAsync();
		return await applicationRepository.GetAsync(x => x.Id == id && x.TenantId == school)
			?? throw new EntityNotFoundException(typeof(EmployeeApplication), id);
	}
}
