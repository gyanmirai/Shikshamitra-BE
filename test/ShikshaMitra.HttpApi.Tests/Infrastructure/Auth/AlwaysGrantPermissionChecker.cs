using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Security.Claims;

namespace ShikshaMitra.Infrastructure.Auth;

/// <summary>
/// Replaces ABP's default permission checker in API tests so that
/// all permission-based [Authorize(permission)] attributes pass for signed-in requests.
/// Anonymous requests hold no permissions, as in the real checker.
/// </summary>
[Dependency(ReplaceServices = true)]
[ExposeServices(typeof(IPermissionChecker))]
public class AlwaysGrantPermissionChecker(IHttpContextAccessor httpContextAccessor, ICurrentPrincipalAccessor principalAccessor)
	: IPermissionChecker, ITransientDependency
{
	public const string TestPermissionsHeader = "X-Test-Permissions";

	public Task<bool> IsGrantedAsync(string name) => IsGrantedAsync(principalAccessor.Principal, name);

	public Task<bool> IsGrantedAsync(ClaimsPrincipal? claimsPrincipal, string name) =>
		Task.FromResult(IsGranted(claimsPrincipal, name));

	public Task<MultiplePermissionGrantResult> IsGrantedAsync(string[] names) =>
		IsGrantedAsync(principalAccessor.Principal, names);

	public Task<MultiplePermissionGrantResult> IsGrantedAsync(ClaimsPrincipal? claimsPrincipal, string[] names)
	{
		var result = new MultiplePermissionGrantResult();
		foreach (var name in names)
		{
			result.Result[name] = IsGranted(claimsPrincipal, name) ? PermissionGrantResult.Granted : PermissionGrantResult.Prohibited;
		}
		return Task.FromResult(result);
	}

	private bool IsGranted(ClaimsPrincipal? claimsPrincipal, string name)
	{
		if (httpContextAccessor.HttpContext != null && claimsPrincipal?.Identity?.IsAuthenticated != true)
		{
			return false;
		}

		var headers = httpContextAccessor.HttpContext?.Request.Headers;
		if (headers == null || !headers.ContainsKey(TestPermissionsHeader))
		{
			return true;
		}

		var permissions = headers[TestPermissionsHeader]
			.ToString()
			.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		return permissions.Contains(name, StringComparer.OrdinalIgnoreCase);
	}
}
