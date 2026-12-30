using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Students.Records;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.TenantManagement;
using Volo.Abp.Threading;

namespace ShikshaMitra.BackgroundWorkers;

public class StudentDashboardPreviewRefreshWorker : AsyncPeriodicBackgroundWorkerBase
{
	public StudentDashboardPreviewRefreshWorker(AbpAsyncTimer timer, IServiceScopeFactory serviceScopeFactory)
		: base(timer, serviceScopeFactory)
	{
		Timer.Period = 60 * 60 * 1000;
	}

	protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext workerContext)
	{
		var logger = workerContext.ServiceProvider.GetRequiredService<ILogger<StudentDashboardPreviewRefreshWorker>>();

		try
		{
			if (!StudentDashboardPreviewSchedule.IsScheduledWindowOpen(DateTime.UtcNow))
			{
				return;
			}

			var dashboardAppService = workerContext.ServiceProvider.GetRequiredService<StudentDashboardAppService>();
			var batch = workerContext.ServiceProvider.GetRequiredService<StudentDashboardPreviewBatch>();
			var tenantRepository = workerContext.ServiceProvider.GetRequiredService<ITenantRepository>();
			var tenants = await tenantRepository.GetListAsync(cancellationToken: workerContext.CancellationToken);
			var (completed, failed) = await batch.RunAsync(
				tenants.Select(tenant => tenant.Id),
				dashboardAppService.RefreshExistingPreviewsAsync,
				workerContext.CancellationToken);

			logger.LogInformation(
				"Student dashboard preview refresh completed for {CompletedTenantCount} tenants and failed for {FailedTenantCount} tenants.",
				completed, failed);
		}
		catch (Exception ex) when (!workerContext.CancellationToken.IsCancellationRequested)
		{
			logger.LogError(ex, "StudentDashboardPreviewRefreshWorker: failed to queue daily dashboard refresh jobs.");
		}
	}
}
