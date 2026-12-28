using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Notifications;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Timing;

namespace ShikshaMitra.BackgroundWorkers;

public sealed class AcademicNotificationReminderWorker(AbpAsyncTimer timer, IServiceScopeFactory scopes)
	: AcademicNotificationWorker(timer, scopes)
{
	protected override async Task RunSchoolAsync(IServiceProvider services, CancellationToken cancellationToken)
	{
		var configuration = services.GetRequiredService<IConfiguration>();
		var tenantId = services.GetRequiredService<ICurrentTenant>().Id;
		if (NotificationQueueWorkerConfiguration.IsSchoolPaused(configuration, tenantId)) return;
		var now = new DateTimeOffset(services.GetRequiredService<IClock>().Now.ToUniversalTime());
		var budget = SchoolTurnBudget(configuration);
		var elapsed = Stopwatch.StartNew();
		await ProvisionHrDefaultsAsync(services, cancellationToken);
		var scheduler = services.GetRequiredService<INotificationDueScheduler>();
		for (var page = 0; page < 4; page++)
		{
			if (NotificationQueueWorkerConfiguration.IsSchoolPaused(configuration, tenantId)) return;
			var remaining = budget - elapsed.Elapsed;
			if (remaining < TimeSpan.FromSeconds(2)) return;
			var result = await scheduler.ScanAsync(now, 100, cancellationToken, readTimeout: remaining / 2);
			if (!result.HasMore) break;
		}
	}

	// Missing HR defaults must not stop the school's other reminders. The next turn tries again.
	private static async Task ProvisionHrDefaultsAsync(IServiceProvider services, CancellationToken cancellationToken)
	{
		try
		{
			await services.GetRequiredService<HrNotificationDefaults>().ProvisionAsync(cancellationToken);
		}
		catch (Exception error) when (error is not OperationCanceledException)
		{
			services.GetRequiredService<ILogger<AcademicNotificationReminderWorker>>()
				.LogWarning(error, "HR notification defaults could not be added.");
		}
	}
}
