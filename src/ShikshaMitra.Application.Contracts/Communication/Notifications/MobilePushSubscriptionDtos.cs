using System;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Communication.Notifications;

[DisableAuditing]
public sealed record RegisterMobilePushSubscriptionDto(Guid InstallationId, [Required, StringLength(4096)] string Token)
{
	public override string ToString() => nameof(RegisterMobilePushSubscriptionDto);
}

public sealed record MobilePushSubscriptionDto(Guid Id, Guid InstallationId, bool IsEnabled);

public interface IMobilePushSubscriptionAppService : IApplicationService
{
	Task<MobilePushSubscriptionDto> RegisterAsync(RegisterMobilePushSubscriptionDto input, CancellationToken cancellationToken = default);
	Task DisableAsync(Guid installationId, CancellationToken cancellationToken = default);
}
