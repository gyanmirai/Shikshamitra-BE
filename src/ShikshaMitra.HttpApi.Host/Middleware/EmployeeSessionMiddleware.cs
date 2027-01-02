using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Volo.Abp.Users;

namespace ShikshaMitra.Middleware;

// A signed access token can outlive its stored grant. Read the indexed account state on each server.
public sealed class EmployeeSessionMiddleware(IDbContextProvider<AccessReadDbContext> access, ICurrentUser actor,
	ICurrentTenant tenant, IUnitOfWorkManager units, IConfiguration configuration, MfaSessionProof proof, UserSessionProof sessions)
	: IMiddleware, ITransientDependency
{
	private readonly bool enforce = configuration.GetValue("Security:RequirePrivilegedMfa", true) &&
		!configuration.GetValue("Security:PauseAuthenticatorLogin", false);

	public async Task InvokeAsync(HttpContext context, RequestDelegate next)
	{
		if (actor.Id is { } id && context.Request.Path.StartsWithSegments("/api"))
		{
			var status = await CheckAsync(id, actor.TenantId, context);
			if (status != StatusCodes.Status200OK)
			{
				context.Response.StatusCode = status;
				if (status == StatusCodes.Status403Forbidden)
					await context.Response.WriteAsJsonAsync(new { errorCode = "MFA_ENROLLMENT_REQUIRED" });
				return;
			}
		}

		await next(context);
	}

	private async Task<int> CheckAsync(Guid id, Guid? school, HttpContext context)
	{
		using var accountTenant = tenant.Change(school);
		using var read = units.Begin(requiresNew: true, isTransactional: false);
		var db = await access.GetDbContextAsync();
		var requireMfa = enforce || context.Request.Path.StartsWithSegments("/api/security/support-access");
		var hasSessionProof = UserSessionProof.IsPresent(context.User);
		if (!requireMfa && !hasSessionProof)
			return await db.IsDisabledAsync(id, school, context.RequestAborted)
				? StatusCodes.Status401Unauthorized : StatusCodes.Status200OK;

		// The claim only selects a query. Verify both proofs against the current account below.
		var state = MfaSessionProof.IsPresent(context.User)
			? await db.GetEnrolledOrCurrentLoginStateAsync(id, school, context.RequestAborted)
			: await db.GetLoginStateAsync(id, school, context.RequestAborted);
		if (state is not { Active: true }) return StatusCodes.Status401Unauthorized;
		if (hasSessionProof && !sessions.IsVerified(context.User, id, school, state.Stamp))
			return StatusCodes.Status401Unauthorized;
		if (!requireMfa) return StatusCodes.Status200OK;
		if (state.Enrolled)
			return proof.IsVerified(context.User, id, school, state.Stamp)
				? StatusCodes.Status200OK : StatusCodes.Status401Unauthorized;

		if (state.Privileged && !IsEnrollment(context.Request)) return StatusCodes.Status403Forbidden;
		return StatusCodes.Status200OK;
	}

	private static bool IsEnrollment(HttpRequest request) =>
		HttpMethods.IsPost(request.Method) &&
		(request.Path == "/api/security/me/authenticator/begin" || request.Path == "/api/security/me/authenticator/confirm");
}
