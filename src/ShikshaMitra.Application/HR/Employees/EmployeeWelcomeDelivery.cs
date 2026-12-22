using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees;

internal static class EmployeeWelcomeDelivery
{
	// Completing a nested ABP unit of work does not commit its parent.
	internal static Task ScheduleWelcomeAsync(
		this IEmployeeEmailService mailer, IUnitOfWork? transaction, ICurrentTenant tenant, ILogger logger,
		Guid employeeId, string? email, string name, string username, string temporaryPassword)
	{
		var tenantId = tenant.Id;
		async Task SendAsync()
		{
			using var scope = tenant.Change(tenantId);
			logger.LogInformation("Created staff {EmployeeId}.", employeeId);
			await mailer.SendAfterCommitAsync(logger, employeeId, email, name, username, temporaryPassword);
		}

		if (transaction == null) return SendAsync();
		transaction.OnCompleted(SendAsync);
		return Task.CompletedTask;
	}

	// Account creation has committed. Never retry creation or persist credentials for redelivery.
	internal static async Task SendAfterCommitAsync(
		this IEmployeeEmailService mailer, ILogger logger, Guid employeeId, string? email,
		string name, string username, string temporaryPassword)
	{
		if (string.IsNullOrWhiteSpace(email))
		{
			logger.LogWarning("Welcome email skipped for staff {EmployeeId} without a recipient.", employeeId);
			return;
		}

		try
		{
			await mailer.SendWelcomeEmailAsync(email, name, username, temporaryPassword);
			logger.LogInformation("Welcome email submitted for staff {EmployeeId}.", employeeId);
		}
		catch (Exception exception)
		{
			// The provider exception can contain addresses, credentials or the message body.
			logger.LogError(
				"Welcome email failed for staff {EmployeeId} ({FailureType}). Use Forgot password for recovery.",
				employeeId, exception.GetType().Name);
		}
	}
}
