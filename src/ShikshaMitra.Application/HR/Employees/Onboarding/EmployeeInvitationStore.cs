using System.Linq;
using System.Threading.Tasks;
using System;
using Microsoft.Extensions.Logging;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Volo.Abp;

namespace ShikshaMitra.HR.Employees.Onboarding;

/// <summary>Serialize invitation creation for each normalized email, retrying only a number collision.</summary>
public class EmployeeInvitationStore(
	IRepository<EmployeeApplication, Guid> applicationRepository,
	IEmployeeRepository employeeRepository,
	IEmployeeInvitationWriteLock invitationWriteLock,
	EmployeeInvitationLinks links,
	IGuidGenerator guids,
	ICurrentTenant tenant,
	IDataFilter dataFilter,
	IUnitOfWorkManager unitOfWorkManager,
	IAsyncQueryableExecuter queries,
	ILogger<EmployeeInvitationStore> logger) : ITransientDependency
{
	private const int MaxApplicationNumberInsertAttempts = 5;

	internal async Task<EmployeeApplication> InsertInvitationWithRetryAsync(
		CreateEmployeeApplicationInviteDto input,
		string token,
		DateTime now, EmployeeWorkAssignmentSummaryDto? workAssignment)
	{
		var normalizedEmail = input.Email.Trim().ToLowerInvariant();
		for (var attempt = 1; attempt <= MaxApplicationNumberInsertAttempts; attempt++)
		{
			var application = new EmployeeApplication(
				guids.Create(),
				tenant.Id,
				CreateApplicationNumber(now),
				EmployeeInvitationLinks.HashToken(token),
				links.Protect(token),
				now.AddDays(EmployeeInvitationWorkflow.TokenExpiryDays),
				now,
				input.FirstName,
				input.MiddleName,
				input.LastName,
				input.Email,
				input.MobileNo,
				input.PositionAppliedFor,
				input.DepartmentAppliedFor);

			if (workAssignment != null) EmployeeApplicationFormMapper.ApplyWorkAssignment(application, workAssignment);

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
				logger.LogWarning(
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
		var employeeQuery = await employeeRepository.GetQueryableAsync();
		if (await queries.AnyAsync(employeeQuery.Where(x => x.Email != null && x.Email.ToLower() == normalizedEmail)))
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
		var hasOpenApplication = await queries.AnyAsync(applicationQuery.Where(x =>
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

	private string CreateApplicationNumber(DateTime now) =>
		$"EA-{now:yyyyMMddHHmmss}-{guids.Create().ToString("N")[^10..].ToUpperInvariant()}";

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
