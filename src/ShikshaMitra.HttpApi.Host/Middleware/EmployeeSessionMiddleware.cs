using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using OpenIddict.Abstractions;
using ShikshaMitra.Controllers.HR.Employees;
using ShikshaMitra.EntityFrameworkCore.HR.Employees;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.OpenIddict.Controllers;
using Volo.Abp.Uow;
using Volo.Abp.Users;

namespace ShikshaMitra.Middleware;

// A signed access token can outlive its stored grant. Read the indexed account state on each server.
public sealed class EmployeeSessionMiddleware(IDbContextProvider<AccessReadDbContext> access, ICurrentUser actor,
	ICurrentTenant tenant, IUnitOfWorkManager units, EmployeeDirectoryRead directory)
	: IMiddleware, ITransientDependency
{
	public async Task InvokeAsync(HttpContext context, RequestDelegate next)
	{
		if (actor.Id is { } id && tenant.Id is { } school && context.Request.Path.StartsWithSegments("/api"))
		{
			if (await IsDisabledAsync(id, school, context))
			{
				context.Response.StatusCode = StatusCodes.Status401Unauthorized;
				return;
			}

			if (actor.IsAuthenticated && actor.TenantId == school && IsDirectoryRead(context))
			{
				await directory.RunRequestAsync(() => next(context));
				return;
			}
		}

		// OpenIddict has parsed the grant and the school is resolved. Keep the token
		// action, its transaction and the post-commit identity update in the same scope.
		if (IsPasswordGrant(context))
		{
			await EmployeeDirectoryRead.RunPasswordGrantAsync(() => next(context));
			return;
		}

		await next(context);
	}

	private static bool IsPasswordGrant(HttpContext context)
	{
		if (!HttpMethods.IsPost(context.Request.Method)) return false;
		var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
		return action?.MethodInfo.DeclaringType == typeof(TokenController) &&
			action.MethodInfo.Name == nameof(TokenController.HandleAsync) &&
			context.GetOpenIddictServerRequest()?.IsPasswordGrantType() == true;
	}

	private static bool IsDirectoryRead(HttpContext context)
	{
		if (!HttpMethods.IsGet(context.Request.Method)) return false;
		var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
		return action?.ControllerTypeInfo.AsType() == typeof(EmployeesController) &&
			action.MethodInfo.Name is nameof(EmployeesController.GetAllEmployeesAsync) or nameof(EmployeesController.GetEmployeeOptionsAsync);
	}

	private async Task<bool> IsDisabledAsync(Guid id, Guid school, HttpContext context)
	{
		// Dispose the account read before endpoints start their own write transactions.
		using var read = units.Begin(requiresNew: true, isTransactional: false);
		var db = await access.GetDbContextAsync();
		return await db.IsDisabledAsync(id, school, context.RequestAborted);
	}
}