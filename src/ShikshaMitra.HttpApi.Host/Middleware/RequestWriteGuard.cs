using System;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using OpenIddict.Abstractions;
using ShikshaMitra.Controllers;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;

namespace ShikshaMitra.Middleware;

public sealed class RequestWriteGuard(IHttpContextAccessor accessor) : IRequestWriteGuard, ITransientDependency
{
	public void Validate(ChangeTracker tracker)
	{
		var context = accessor.HttpContext;
		if (context == null) return;
		if (context.GetEndpoint()?.Metadata.GetMetadata<ReadOnlyOperationAttribute>() != null)
		{
			if (!tracker.AutoDetectChangesEnabled) tracker.DetectChanges();
			if (tracker.HasChanges()) throw new NotSupportedException("This operation is read-only.");
			return;
		}

		if (context.GetOpenIddictServerRequest()?.IsPasswordGrantType() != true) return;
		if (!tracker.AutoDetectChangesEnabled) tracker.DetectChanges();
		foreach (var entry in tracker.Entries())
		{
			if (entry.State is EntityState.Unchanged or EntityState.Detached) continue;
			if (entry.Entity is IdentityUser && entry.State == EntityState.Modified) continue;
			if (entry.Entity is IdentityUserPasswordHistory && entry.State is EntityState.Added or EntityState.Deleted) continue;
			if (entry.Entity is IdentitySecurityLog && entry.State == EntityState.Added) continue;
			if (entry.Entity is IdentitySession or IdentityUserToken) continue;
			throw new NotSupportedException("A password grant can only save sign-in state.");
		}
	}
}