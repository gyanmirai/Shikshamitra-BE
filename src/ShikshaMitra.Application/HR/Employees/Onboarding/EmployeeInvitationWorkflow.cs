using System.Threading.Tasks;
using System;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees.Onboarding;

public class EmployeeInvitationWorkflow(
	IRepository<EmployeeApplication, Guid> applicationRepository,
	EmployeeApplicationAccess access,
	EmployeeInvitationStore store,
	EmployeeInvitationLinks links,
	IEmployeeOnboardingInvitationEmailService invitationEmailService,
	EmployeeWorkAssignmentValidator workAssignmentValidator,
	ICurrentTenant tenant,
	IClock clock,
	IUnitOfWorkManager unitOfWorkManager) : ITransientDependency
{
	internal const int TokenExpiryDays = 30;

	internal async Task<EmployeeApplicationInviteDto> CreateAsync(CreateEmployeeApplicationInviteDto input)
	{
		// Do not hold the request transaction across the independent invite insert.
		using (unitOfWorkManager.Begin(requiresNew: true, isTransactional: false))
			await access.RequireSchoolScopeAsync();
		var workAssignment = input.WorkAssignment == null ? null : await workAssignmentValidator.ValidateAsync(input.WorkAssignment);

		var token = EmployeeInvitationLinks.CreateRawToken();
		var now = clock.Now;
		var publicPath = EmployeeInvitationLinks.CreatePublicPath(token);
		var application = await store.InsertInvitationWithRetryAsync(input, token, now, workAssignment);
		var emailResult = await invitationEmailService.SendInvitationAsync(application, publicPath);
		return CreateInviteResponse(application, token, emailResult);
	}

	internal async Task<EmployeeApplicationInviteDto> RegenerateLinkAsync(Guid id)
	{
		var application = await access.GetApplicationAsync(id);
		if (tenant.Id is not Guid school || application.TenantId != school)
			throw new Volo.Abp.Authorization.AbpAuthorizationException();
		var token = EmployeeInvitationLinks.CreateRawToken();
		var now = clock.Now;
		var publicPath = EmployeeInvitationLinks.CreatePublicPath(token);
		application.RegenerateInvitationToken(
			EmployeeInvitationLinks.HashToken(token),
			links.Protect(token),
			now.AddDays(TokenExpiryDays),
			now);
		application = await applicationRepository.UpdateAsync(application, autoSave: true);
		var emailResult = await invitationEmailService.SendInvitationAsync(application, publicPath);
		return CreateInviteResponse(application, token, emailResult);
	}

	private static EmployeeApplicationInviteDto CreateInviteResponse(
		EmployeeApplication application,
		string token,
		EmployeeOnboardingInvitationEmailResult emailResult)
	{
		var publicPath = EmployeeInvitationLinks.CreatePublicPath(token);
		return new EmployeeApplicationInviteDto
		{
			Application = EmployeeApplicationProjection.ToDto(application, publicPath),
			Token = token,
			PublicPath = publicPath,
			TokenExpiresAt = application.TokenExpiresAt,
			EmailDeliverySucceeded = emailResult.Succeeded,
			EmailDeliveryMessage = emailResult.Message
		};
	}
}
