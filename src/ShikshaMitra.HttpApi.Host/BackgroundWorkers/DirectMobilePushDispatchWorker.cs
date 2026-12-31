using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;

namespace ShikshaMitra.BackgroundWorkers;

public sealed class DirectMobilePushDispatchWorker(AbpAsyncTimer timer, IServiceScopeFactory scopes)
	: AcademicNotificationWorker(timer, scopes)
{
	protected override Task RunSchoolAsync(IServiceProvider services, CancellationToken cancellationToken) =>
		services.GetRequiredService<DirectMobilePushQueue>().RunAsync(
			services.GetRequiredService<ICurrentTenant>().Id!.Value, 10, cancellationToken);
}
