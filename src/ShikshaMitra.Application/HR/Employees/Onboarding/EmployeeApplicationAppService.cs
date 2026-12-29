using System.Linq;
using System.Threading.Tasks;
using System;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp;

namespace ShikshaMitra.HR.Employees.Onboarding;

[RemoteService(false)]
public class EmployeeApplicationAppService(
	IRepository<EmployeeApplication, Guid> applicationRepository,
	EmployeeApplicationAccess access) : ApplicationService, IEmployeeApplicationAppService
{
	// Directory reads should never activate compensation, invitation delivery or file storage.
	private EmployeeInvitationLinks Links => LazyServiceProvider.LazyGetRequiredService<EmployeeInvitationLinks>();
	private EmployeeInvitationWorkflow Invitations => LazyServiceProvider.LazyGetRequiredService<EmployeeInvitationWorkflow>();
	private EmployeeApplicationFiles Files => LazyServiceProvider.LazyGetRequiredService<EmployeeApplicationFiles>();
	private EmployeeCandidateSubmission Submission => LazyServiceProvider.LazyGetRequiredService<EmployeeCandidateSubmission>();
	private EmployeeApplicationFinalizer Finalizer => LazyServiceProvider.LazyGetRequiredService<EmployeeApplicationFinalizer>();

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.View)]
	public async Task<PagedResultDto<EmployeeApplicationListItemDto>> GetListAsync(GetEmployeeApplicationListInput input)
	{
		var school = await access.RequireSchoolScopeAsync();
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
		var application = await access.GetApplicationAsync(id);
		var canShareLink = CurrentTenant.Id is Guid tenant && application.TenantId == tenant &&
			application.Status == EmployeeApplicationStatus.InvitationSent &&
			!application.SubmittedAt.HasValue && application.TokenExpiresAt > Clock.Now &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Edit);
		return EmployeeApplicationProjection.ToDto(application,
			canShareLink ? Links.CreatePublicPathFromStoredToken(application) : null);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Edit)]
	public async Task<EmployeeApplicationDto> UpdateStatusAsync(Guid id, EmployeeApplicationStatusUpdateDto input)
	{
		var application = await access.GetApplicationAsync(id);
		application.ChangeStatus(input.Status, input.Reason);
		application = await applicationRepository.UpdateAsync(application, autoSave: true);
		return EmployeeApplicationProjection.ToDto(application);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Delete)]
	public async Task DeleteAsync(Guid id)
	{
		var application = await access.GetApplicationAsync(id);
		if (application.Status == EmployeeApplicationStatus.Finalized)
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationCannotDeleteFinalized);
		}

		await applicationRepository.DeleteAsync(application, autoSave: true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Add)]
	public Task<EmployeeApplicationInviteDto> CreateAsync(CreateEmployeeApplicationInviteDto input) =>
		Invitations.CreateAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Edit)]
	public Task<EmployeeApplicationInviteDto> RegenerateLinkAsync(Guid id) =>
		Invitations.RegenerateLinkAsync(id);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.View)]
	public Task<EmployeeApplicationFileDto?> GetResumeAsync(Guid id) =>
		Files.GetResumeAsync(id);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.View)]
	public Task<EmployeeApplicationFileDto?> GetPhotoAsync(Guid id) =>
		Files.GetPhotoAsync(id);

	[AllowAnonymous]
	public Task<PublicEmployeeApplicationDto> GetPublicAsync(string token) =>
		Submission.GetPublicAsync(token);

	[AllowAnonymous]
	public Task<EmployeeApplicationDto> SubmitPublicAsync(
		string token,
		PublicEmployeeApplicationSubmitDto input,
		EmployeeApplicationFileInput? resume,
		EmployeeApplicationFileInput? photo) =>
		Submission.SubmitPublicAsync(token, input, resume, photo);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Finalize)]
	public Task<EmployeeApplicationFinalizeResultDto> FinalizeAsync(Guid id, FinalizeEmployeeApplicationDto input) =>
		Finalizer.FinalizeAsync(id, input);
}
