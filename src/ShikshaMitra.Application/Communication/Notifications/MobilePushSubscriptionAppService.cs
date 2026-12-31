using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Communication.Notifications;

[Authorize, RemoteService(false), DisableAuditing]
public class MobilePushSubscriptionAppService(NotificationSelfIdentity identity,
	IDataProtectionProvider protection, IRepository<MobilePushSubscription, Guid> subscriptions,
	INotificationPersonalWriteLock writeLock, IDataFilter filters) : ApplicationService, IMobilePushSubscriptionAppService
{
	[UnitOfWork(true)]
	public virtual async Task<MobilePushSubscriptionDto> RegisterAsync(RegisterMobilePushSubscriptionDto input, CancellationToken cancellationToken = default)
	{
		var owner = await identity.RequireAsync(cancellationToken);
		if (input.InstallationId == Guid.Empty || string.IsNullOrWhiteSpace(input.Token) || input.Token.Length > 4096 || input.Token.Any(char.IsWhiteSpace))
			throw new BusinessException(NotificationErrorCodes.PushSubscriptionInvalid);
		await writeLock.AcquireMobileInstallationAsync(input.InstallationId, cancellationToken);
		// The installation UUID is a random, locally stored capability. Transfer only that installation,
		// even when its previous account belongs to another tenant. Never return previous ownership.
		using (filters.Disable<IMultiTenant>())
		{
			var previous = await AsyncExecuter.ToListAsync((await subscriptions.GetQueryableAsync()).Where(x =>
				x.InstallationId == input.InstallationId && x.IsEnabled &&
				(x.TenantId != owner.TenantId || x.UserId != owner.UserId)), cancellationToken);
			foreach (var subscription in previous)
			{
				subscription.Disable();
				await subscriptions.UpdateAsync(subscription, autoSave: true, cancellationToken: cancellationToken);
			}
		}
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

	[UnitOfWork(true)]
	public virtual async Task DisableAsync(Guid installationId, CancellationToken cancellationToken = default)
	{
		var owner = await identity.RequireAsync(cancellationToken);
		if (installationId == Guid.Empty) throw new BusinessException(NotificationErrorCodes.PushSubscriptionInvalid);
		await writeLock.AcquireMobileInstallationAsync(installationId, cancellationToken);
		var row = await AsyncExecuter.FirstOrDefaultAsync((await subscriptions.GetQueryableAsync()).Where(x =>
			x.TenantId == owner.TenantId && x.UserId == owner.UserId && x.InstallationId == installationId && x.IsEnabled), cancellationToken);
		if (row == null) return;
		row.Disable();
		await subscriptions.UpdateAsync(row, autoSave: true, cancellationToken: cancellationToken);
	}
}
