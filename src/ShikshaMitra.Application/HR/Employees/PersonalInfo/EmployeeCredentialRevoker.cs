using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenIddict.Abstractions;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.OpenIddict.Authorizations;
using Volo.Abp.OpenIddict.Tokens;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees.PersonalInfo;

public class EmployeeCredentialRevoker(IUnitOfWorkManager units, IOpenIddictTokenManager tokens,
	IOpenIddictAuthorizationManager authorizations, IOpenIddictTokenCache<OpenIddictTokenModel> tokenCache,
	IOpenIddictAuthorizationCache<OpenIddictAuthorizationModel> authorizationCache) : ITransientDependency
{
	public async Task RevokeAsync(Guid userId, string errorCode)
	{
		foreach (var token in await tokens.FindBySubjectAsync(userId.ToString()).ToListAsync())
		{
			if (await tokens.GetStatusAsync(token) != OpenIddictConstants.Statuses.Valid) continue;
			var model = (OpenIddictTokenModel) token;
			units.Current!.OnCompleted(async () => await tokenCache.RemoveAsync(model, CancellationToken.None));
			try
			{
				if (!await tokens.TryRevokeAsync(token)) throw new BusinessException(errorCode);
			}
			finally { await tokenCache.RemoveAsync(model, CancellationToken.None); }
		}
		foreach (var authorization in await authorizations.FindBySubjectAsync(userId.ToString()).ToListAsync())
		{
			if (await authorizations.GetStatusAsync(authorization) != OpenIddictConstants.Statuses.Valid) continue;
			var model = (OpenIddictAuthorizationModel) authorization;
			units.Current!.OnCompleted(async () => await authorizationCache.RemoveAsync(model, CancellationToken.None));
			try
			{
				if (!await authorizations.TryRevokeAsync(authorization)) throw new BusinessException(errorCode);
			}
			finally { await authorizationCache.RemoveAsync(model, CancellationToken.None); }
		}
	}
}
