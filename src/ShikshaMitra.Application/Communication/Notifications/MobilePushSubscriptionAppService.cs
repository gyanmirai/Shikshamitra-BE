using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Communication.Notifications;

[Authorize, RemoteService(false), DisableAuditing]
public class MobilePushSubscriptionAppService(NotificationSelfIdentity identity,
	IDataProtectionProvider protection, IRepository<MobilePushSubscription, Guid> subscriptions,
	INotificationPersonalWriteLock writeLock) : ApplicationService, IMobilePushSubscriptionAppService
{
	[UnitOfWork(true)]
	public virtual async Task<MobilePushSubscriptionDto> RegisterAsync(RegisterMobilePushSubscriptionDto input, CancellationToken cancellationToken = default)
	{
		var owner = await identity.RequireAsync(cancellationToken);
		if (input.InstallationId == Guid.Empty || string.IsNullOrWhiteSpace(input.Token) || input.Token.Length > 4096 || input.Token.Any(char.IsWhiteSpace))
			throw new BusinessException(NotificationErrorCodes.PushSubscriptionInvalid);
		await writeLock.AcquireAsync([$"mobile-push:{owner.UserId:N}:{input.InstallationId:N}"], cancellationToken);
		var row = await AsyncExecuter.FirstOrDefaultAsync((await subscriptions.GetQueryableAsync()).Where(x =>
			x.TenantId == owner.TenantId && x.UserId == owner.UserId && x.InstallationId == input.InstallationId), cancellationToken);
		var token = protection.CreateProtector("Notifications.MobilePush.Token.v1", owner.TenantId.ToString("N"), owner.UserId.ToString("N"), input.InstallationId.ToString("N")).Protect(input.Token);
		if (row == null)
		{
			row = new MobilePushSubscription(GuidGenerator.Create(), owner.TenantId, owner.UserId, input.InstallationId, token, DateTimeOffset.UtcNow);
			await subscriptions.InsertAsync(row, autoSave: true, cancellationToken: cancellationToken);
		}
		else
		{
			row.Register(token, DateTimeOffset.UtcNow);
			await subscriptions.UpdateAsync(row, autoSave: true, cancellationToken: cancellationToken);
		}
		return new(row.Id, row.InstallationId, row.IsEnabled);
	}
}
