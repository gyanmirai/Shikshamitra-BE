using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Application.Communication;

public sealed record AnnouncementDeliveryArgs(Guid TenantId, Guid AnnouncementId, Guid UserId, DateTimeOffset PublishAt);

public sealed class AnnouncementDeliveryJob(
	CommunicationAppService announcements,
	ICurrentTenant tenant,
	IUnitOfWorkManager units,
	IdentityUserManager users,
	IUserClaimsPrincipalFactory<IdentityUser> principals,
	ICurrentPrincipalAccessor principalAccessor)
	: AsyncBackgroundJob<AnnouncementDeliveryArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(AnnouncementDeliveryArgs args)
	{
		using var school = tenant.Change(args.TenantId);
		using var unit = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		var user = await users.FindByIdAsync(args.UserId.ToString());
		using var actor = principalAccessor.Change(user is { IsActive: true } && user.TenantId == args.TenantId
			? await principals.CreateAsync(user)
			: new ClaimsPrincipal());

		await announcements.DispatchScheduledAnnouncementAsync(args);
		await unit.CompleteAsync();
	}
}
