using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.HR.Employees;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Controllers;

public sealed class LastSignInWriter(
	IUnitOfWorkManager units,
	ICurrentTenant tenant,
	IDbContextProvider<ShikshaMitraDbContext> contexts,
	IdentityUserManager users,
	EmployeeDirectoryRead directory,
	ILogger<LastSignInWriter> logger) : ITransientDependency
{
	public Task RecordAsync(Guid userId, DateTimeOffset signedInAt)
	{
		// Preserve ABP's post-commit behavior. A rolled-back grant must never advance the time.
		var school = tenant.Id;
		if (units.Current is not { } current) return SaveAsync(school, userId, signedInAt);
		current.OnCompleted(() => SaveAsync(school, userId, signedInAt));
		return Task.CompletedTask;
	}

	private async Task SaveAsync(Guid? school, Guid userId, DateTimeOffset signedInAt)
	{
		try
		{
			using var scope = tenant.Change(school);
			using var unit = units.Begin(requiresNew: true, isTransactional: true);
			var db = await contexts.GetDbContextAsync();
			if (db.Database.IsNpgsql())
			{
				// Serialize only this account. Read its current concurrency stamp after the lock,
				// including when a second API process has just committed a newer timestamp.
				if (db.Database.CurrentTransaction is null)
					throw new InvalidOperationException("Recording the sign-in requires a transaction.");
				await db.Database.ExecuteSqlInterpolatedAsync($"""
					SELECT 1 FROM "AbpUsers"
					WHERE "Id" = {userId} AND "TenantId" IS NOT DISTINCT FROM {school} AND NOT "IsDeleted"
					FOR UPDATE
					""");
			}

			var user = await users.FindByIdAsync(userId.ToString());
			if (user == null || user.TenantId != school || user.LastSignInTime >= signedInAt) return;
			user.SetLastSignInTime(signedInAt);
			if (!(await users.UpdateAsync(user)).Succeeded)
			{
				logger.LogWarning("Identity rejected the last sign-in time update.");
				return;
			}
			await unit.CompleteAsync();
			directory.SignInCompleted();
		}
		catch (Exception exception)
		{
			// The grant is already committed. Keep ancillary failures observable without logging user data.
			logger.LogWarning("Could not record the last sign-in time ({ExceptionType}).", exception.GetType().Name);
		}
	}
}