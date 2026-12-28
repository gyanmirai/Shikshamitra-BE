using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Academic.HomeworkAssignment;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Threading;

namespace ShikshaMitra.BackgroundWorkers;

public class HomeworkScheduledPublicationWorker : AsyncPeriodicBackgroundWorkerBase
{
	public HomeworkScheduledPublicationWorker(AbpAsyncTimer timer, IServiceScopeFactory serviceScopeFactory)
		: base(timer, serviceScopeFactory)
	{
		Timer.Period = 60 * 1000;
	}

	protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext workerContext)
	{
		var logger = workerContext.ServiceProvider.GetRequiredService<ILogger<HomeworkScheduledPublicationWorker>>();
		try
		{
			var service = workerContext.ServiceProvider.GetRequiredService<HomeworkScheduledPublicationService>();
			var count = await service.PublishDueSchedulesAsync(DateTime.UtcNow, workerContext.CancellationToken);
			if (count > 0) logger.LogInformation("Published {Count} due homework division schedules.", count);
		}
		catch (OperationCanceledException) when (workerContext.CancellationToken.IsCancellationRequested)
		{
		}
		catch (Exception exception)
		{
			logger.LogError(exception, "Failed to publish due homework schedules.");
		}
	}
}
