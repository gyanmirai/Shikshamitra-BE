using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.Dashboard;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.BackgroundWorkers;

public class HrDashboardPreviewRefreshWorker : AsyncPeriodicBackgroundWorkerBase
{
	private static readonly TimeSpan StaleRunAfter = TimeSpan.FromHours(2);

	public HrDashboardPreviewRefreshWorker(AbpAsyncTimer timer, IServiceScopeFactory serviceScopeFactory)
		: base(timer, serviceScopeFactory)
	{
		Timer.Period = 60 * 60 * 1000;
	}

	protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext workerContext)
	{
		var logger = workerContext.ServiceProvider.GetRequiredService<ILogger<HrDashboardPreviewRefreshWorker>>();
		Guid? runId = null;
		try
		{
			var dashboardAppService = workerContext.ServiceProvider.GetRequiredService<HRDashboardAppService>();
			var unitOfWorkManager = workerContext.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
			var tenantRepository = workerContext.ServiceProvider.GetRequiredService<ITenantRepository>();
			var currentTenant = workerContext.ServiceProvider.GetRequiredService<ICurrentTenant>();
			var runRepository = workerContext.ServiceProvider.GetRequiredService<IRepository<HrDashboardRefreshRun, Guid>>();
			var clock = workerContext.ServiceProvider.GetRequiredService<IClock>();

			var nowUtc = clock.Now.ToUniversalTime();
			var nowLocal = GetIndiaTime(nowUtc);
			if (nowLocal.Hour < 6)
			{
				return;
			}

			var runKey = $"hr-dashboard-daily:{nowLocal:yyyy-MM-dd}";
			HrDashboardRefreshRun? run;
			using (var uow = unitOfWorkManager.Begin(requiresNew: true, isTransactional: true))
			{
				run = await runRepository.FirstOrDefaultAsync(x => x.RunKey == runKey);
				if (run != null &&
					(run.Status == HrDashboardRefreshRunStatus.Completed ||
					(run.Status == HrDashboardRefreshRunStatus.Running && nowUtc - run.StartedAt < StaleRunAfter)))
				{
					return;
				}

				if (run == null)
				{
					run = new HrDashboardRefreshRun(Guid.NewGuid(), runKey, nowUtc);
					await runRepository.InsertAsync(run, autoSave: true);
				}
				else
				{
					run.Restart(nowUtc);
					await runRepository.UpdateAsync(run, autoSave: true);
				}

				runId = run.Id;
				await uow.CompleteAsync();
			}

			var tenants = await tenantRepository.GetListAsync();
			var queuedTenantCount = 0;
			foreach (var tenant in tenants)
			{
				workerContext.CancellationToken.ThrowIfCancellationRequested();
				try
				{
					using (currentTenant.Change(tenant.Id))
					using (var uow = unitOfWorkManager.Begin(requiresNew: true, isTransactional: false))
					{
						await dashboardAppService.RefreshExistingPreviewsAsync();
						await uow.CompleteAsync();
					}
					queuedTenantCount++;
				}
				catch (Exception ex) when (!workerContext.CancellationToken.IsCancellationRequested)
				{
					logger.LogError(ex, "Could not queue daily HR dashboard refreshes for tenant {TenantId}.", tenant.Id);
				}
			}

			var finishedAt = clock.Now.ToUniversalTime();
			var failedTenantCount = tenants.Count - queuedTenantCount;
			using (var uow = unitOfWorkManager.Begin(requiresNew: true, isTransactional: true))
			{
				if (failedTenantCount == 0)
				{
					run.MarkCompleted(queuedTenantCount, finishedAt);
				}
				else
				{
					run.MarkFailed(
						$"Could not queue HR dashboard refreshes for {failedTenantCount} of {tenants.Count} tenants.",
						finishedAt,
						queuedTenantCount);
				}
				await runRepository.UpdateAsync(run, autoSave: true);
				await uow.CompleteAsync();
			}

			logger.LogInformation(
				"Daily HR dashboard refresh queueing finished. QueuedTenantCount={QueuedTenantCount} FailedTenantCount={FailedTenantCount} FinishedAt={FinishedAt}",
				queuedTenantCount,
				failedTenantCount,
				finishedAt);
		}
		catch (Exception ex)
		{
			if (runId.HasValue)
			{
				await MarkRunFailedAsync(workerContext.ServiceProvider, runId.Value, ex);
			}

			logger.LogError(ex, "HrDashboardPreviewRefreshWorker: failed to queue daily dashboard refresh jobs.");
		}
	}

	private static async Task MarkRunFailedAsync(IServiceProvider serviceProvider, Guid runId, Exception exception)
	{
		var unitOfWorkManager = serviceProvider.GetRequiredService<IUnitOfWorkManager>();
		var runRepository = serviceProvider.GetRequiredService<IRepository<HrDashboardRefreshRun, Guid>>();

		using (var uow = unitOfWorkManager.Begin(requiresNew: true, isTransactional: true))
		{
			var run = await runRepository.FindAsync(runId);
			if (run != null)
			{
				run.MarkFailed(exception.Message, DateTime.UtcNow);
				await runRepository.UpdateAsync(run, autoSave: true);
			}

			await uow.CompleteAsync();
		}
	}

	private static DateTime GetIndiaTime(DateTime utcNow)
	{
		try
		{
			return TimeZoneInfo.ConvertTimeFromUtc(utcNow, TimeZoneInfo.FindSystemTimeZoneById("India Standard Time"));
		}
		catch (Exception) when (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
		{
			return TimeZoneInfo.ConvertTimeFromUtc(utcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"));
		}
		catch
		{
			return utcNow.AddHours(5.5);
		}
	}
}
