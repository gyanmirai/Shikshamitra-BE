using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Security;
using ShikshaMitra.Students.Portal;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.Communication.Notifications;

public sealed record NotificationSelfContext(Guid TenantId, Guid UserId)
{
	public bool IsVerifiedPortalAccount { get; init; }
}

[RemoteService(false)]
public sealed class NotificationSelfIdentity(ICurrentTenant tenant, ICurrentUser current,
	IAuthenticationReader<IdentityUser> users) : ITransientDependency
{
	public async Task<NotificationSelfContext> RequireAsync(CancellationToken cancellationToken)
	{
		if (!current.IsAuthenticated || tenant.Id is not Guid tenantId || current.Id is not Guid userId || current.TenantId != tenantId)
			throw new AbpAuthorizationException();
		var accounts = await users.GetQueryableAsync();
		var user = await users.AsyncExecuter.SingleOrDefaultAsync(
			accounts.Where(x => x.Id == userId && x.TenantId == tenantId && !x.IsDeleted), cancellationToken);
		if (user == null || !user.IsActive || user.LockoutEnabled && user.LockoutEnd > DateTimeOffset.UtcNow)
			throw new AbpAuthorizationException();
		return new(tenantId, userId) { IsVerifiedPortalAccount = StudentPortalAccessService.IsVerifiedAccount(user) };
	}
}
