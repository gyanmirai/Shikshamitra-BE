using System;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

namespace ShikshaMitra.EntityFrameworkCore;

internal static class AuthorizationScopeChanges
{
	internal static IDisposable? Invalidate(ChangeTracker tracker, IAbpLazyServiceProvider? services)
	{
		// ABP entity events can wait until UOW completion. Invalidate at persistence too,
		// including direct context writes, role join changes, imports, and deletions.
		if (services == null || !tracker.Entries().Any(entry =>
			entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
			entry.Entity is UserPermissionDeny or UserScopeAssignment or Employee or IdentityUser or IdentityRole or IdentityUserRole))
			return null;
		var manager = services.LazyGetRequiredService<IUnitOfWorkManager>();
		ScopeLocalReuseInvalidator.ClearCurrentUnitOfWork(manager);
		UserPermissionDenyStore.ClearLocalReuse(manager);
		return new AuthorizationScopeChange(manager);
	}

	private sealed class AuthorizationScopeChange(IUnitOfWorkManager manager) : IDisposable
	{
		public void Dispose()
		{
			ScopeLocalReuseInvalidator.ClearCurrentUnitOfWork(manager);
			UserPermissionDenyStore.ClearLocalReuse(manager);
		}
	}
}