using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Data;
using Microsoft.AspNetCore.Http;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Volo.Abp.Users;

namespace ShikshaMitra.Middleware;

// A signed access token can outlive its stored grant. Read the indexed account state on each server.
public sealed class EmployeeSessionMiddleware(IRepository<IdentityUser, Guid> users, IDataFilter<ISoftDelete> deleted, ICurrentUser actor, ICurrentTenant tenant, IUnitOfWorkManager units)
	: IMiddleware, ITransientDependency
{
	public async Task InvokeAsync(HttpContext context, RequestDelegate next)
	{
		if (actor.Id is { } id && tenant.Id is { } school && context.Request.Path.StartsWithSegments("/api") &&
			await IsDisabledAsync(id, school, context))
		{
			context.Response.StatusCode = StatusCodes.Status401Unauthorized;
			return;
		}

		await next(context);
	}

	private async Task<bool> IsDisabledAsync(Guid id, Guid school, HttpContext context)
	{
		// Dispose the account read before endpoints start their own write transactions.
		using var read = units.Begin(requiresNew: true, isTransactional: false);
		using (deleted.Disable())
			return await users.AnyAsync(x => x.Id == id && x.TenantId == school && (x.IsDeleted || !x.IsActive),
				context.RequestAborted);
	}
}
