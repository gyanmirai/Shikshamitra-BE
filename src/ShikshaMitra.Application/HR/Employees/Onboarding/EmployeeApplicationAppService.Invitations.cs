using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees.Onboarding;

public partial class EmployeeApplicationAppService
{
	private const int TokenExpiryDays = 30;
	private const int MaxApplicationNumberInsertAttempts = 5;

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Add)]
	public async Task<EmployeeApplicationInviteDto> CreateAsync(CreateEmployeeApplicationInviteDto input)
	{
		// Do not hold the request transaction across the independent invite insert.
		using (unitOfWorkManager.Begin(requiresNew: true, isTransactional: false))
			await RequireSchoolScopeAsync();
		var workAssignment = input.WorkAssignment == null ? null : await workAssignmentValidator.Value.ValidateAsync(input.WorkAssignment);

		var token = CreateRawToken();
		var now = Clock.Now;
		var publicPath = CreatePublicPath(token);
		var application = await InsertInvitationWithRetryAsync(input, token, now, workAssignment);
		var emailResult = await invitationEmailService.Value.SendInvitationAsync(application, publicPath);
		return CreateInviteResponse(application, token, emailResult);
	}

	private async Task<EmployeeApplication> InsertInvitationWithRetryAsync(
		CreateEmployeeApplicationInviteDto input,
		string token,
		DateTime now, EmployeeWorkAssignmentSummaryDto? workAssignment)
	{
		var normalizedEmail = input.Email.Trim().ToLowerInvariant();
		for (var attempt = 1; attempt <= MaxApplicationNumberInsertAttempts; attempt++)
		{
			var application = new EmployeeApplication(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				CreateApplicationNumber(now),
				HashToken(token),
				stringEncryptionService.Encrypt(token),
				now.AddDays(TokenExpiryDays),
				now,
				input.FirstName,
				input.MiddleName,
				input.LastName,
				input.Email,
				input.MobileNo,
				input.PositionAppliedFor,
				input.DepartmentAppliedFor);

			if (workAssignment != null) ApplyWorkAssignment(application, workAssignment);

			try
			{
				using var insertionUnitOfWork = unitOfWorkManager.Begin(
					new AbpUnitOfWorkOptions { IsTransactional = true },
					requiresNew: true);
				using var tenantFilter = dataFilter.Enable<IMultiTenant>();
				await invitationWriteLock.AcquireAsync(normalizedEmail);
				await EnsureInviteEmailAvailableAsync(normalizedEmail);
				application = await applicationRepository.InsertAsync(application, autoSave: true);
				await insertionUnitOfWork.CompleteAsync();
				return application;
			}
			catch (Exception ex) when (
				IsApplicationNumberUniqueConstraintViolation(ex) &&
				attempt < MaxApplicationNumberInsertAttempts)
			{
				Logger.LogWarning(
					ex,
					"Staff application number collision detected. Retrying invitation creation (attempt {Attempt}/{MaxAttempts}).",
					attempt + 1,
					MaxApplicationNumberInsertAttempts);
			}
		}

		throw new InvalidOperationException(
			"Staff application invitation retry loop exited unexpectedly.");
	}

	private async Task EnsureInviteEmailAvailableAsync(string normalizedEmail)
	{
		var employeeQuery = await employeeRepository.Value.GetQueryableAsync();
		if (await AsyncExecuter.AnyAsync(employeeQuery.Where(x => x.Email != null && x.Email.ToLower() == normalizedEmail)))
		{
			throw new BusinessException(
					HRErrorCodes.EmployeeApplicationEmailAlreadyInUse,
					"A staff member or open onboarding application already uses this email.")
				.WithData("field", nameof(CreateEmployeeApplicationInviteDto.Email));
		}

		var applicationQuery = await applicationRepository.GetQueryableAsync();
		var terminalStatuses = new[]
		{
			EmployeeApplicationStatus.Finalized,
			EmployeeApplicationStatus.Rejected,
			EmployeeApplicationStatus.Withdrawn
		};
		var hasOpenApplication = await AsyncExecuter.AnyAsync(applicationQuery.Where(x =>
			x.Email != null &&
			x.Email.ToLower() == normalizedEmail &&
			!terminalStatuses.Contains(x.Status)));
		if (hasOpenApplication)
		{
			throw new BusinessException(
					HRErrorCodes.EmployeeApplicationEmailAlreadyInUse,
					"A staff member or open onboarding application already uses this email.")
				.WithData("field", nameof(CreateEmployeeApplicationInviteDto.Email));
		}
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeOnboarding.Edit)]
	public async Task<EmployeeApplicationInviteDto> RegenerateLinkAsync(Guid id)
	{
		var application = await GetApplicationAsync(id);
		if (CurrentTenant.Id is not Guid tenant || application.TenantId != tenant)
			throw new Volo.Abp.Authorization.AbpAuthorizationException();
		var token = CreateRawToken();
		var now = Clock.Now;
		var publicPath = CreatePublicPath(token);
		application.RegenerateInvitationToken(
			HashToken(token),
			stringEncryptionService.Encrypt(token),
			now.AddDays(TokenExpiryDays),
			now);
		application = await applicationRepository.UpdateAsync(application, autoSave: true);
		var emailResult = await invitationEmailService.Value.SendInvitationAsync(application, publicPath);
		return CreateInviteResponse(application, token, emailResult);
	}

	private static EmployeeApplicationInviteDto CreateInviteResponse(
		EmployeeApplication application,
		string token,
		EmployeeOnboardingInvitationEmailResult emailResult)
	{
		var publicPath = CreatePublicPath(token);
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

	private static void ApplyWorkAssignment(EmployeeApplication application, EmployeeWorkAssignmentSummaryDto assignment) =>
		application.SetWorkAssignment(assignment.Mode, assignment.AcademicYearId, assignment.AcademicYearName,
			assignment.OrganizationIds, assignment.OrganizationLabels);

	private string CreateApplicationNumber(DateTime now) =>
		$"EA-{now:yyyyMMddHHmmss}-{GuidGenerator.Create().ToString("N")[^10..].ToUpperInvariant()}";

	private static bool IsApplicationNumberUniqueConstraintViolation(Exception exception)
	{
		for (var current = exception; current != null; current = current.InnerException)
		{
			var message = current.Message;
			if (message.Contains(
				    "IX_EmployeeApplications_TenantId_ApplicationNumber",
				    StringComparison.OrdinalIgnoreCase) ||
			    message.Contains(
				    "AppEmployeeApplications.TenantId, AppEmployeeApplications.ApplicationNumber",
				    StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}

		return false;
	}
}
