using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.BackgroundWorkers;

public class LeaveYearEndSettlementPreviewWorker : AsyncPeriodicBackgroundWorkerBase
{
	public LeaveYearEndSettlementPreviewWorker(AbpAsyncTimer timer, IServiceScopeFactory serviceScopeFactory)
		: base(timer, serviceScopeFactory)
	{
		Timer.Period = 6 * 60 * 60 * 1000;
	}

	protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext workerContext)
	{
		var logger = workerContext.ServiceProvider.GetRequiredService<ILogger<LeaveYearEndSettlementPreviewWorker>>();
		var tenantRepository = workerContext.ServiceProvider.GetRequiredService<ITenantRepository>();
		var currentTenant = workerContext.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var unitOfWorkManager = workerContext.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

		try
		{
			var tenants = await tenantRepository.GetListAsync();
			var processed = 0;
			foreach (var tenant in tenants)
			{
				using var tenantScope = currentTenant.Change(tenant.Id);
				var academicYearRepository = workerContext.ServiceProvider.GetRequiredService<IAcademicYearRepository>();
				var runRepository = workerContext.ServiceProvider.GetRequiredService<IRepository<LeaveYearEndSettlementRun, Guid>>();
				var asyncExecuter = workerContext.ServiceProvider.GetRequiredService<IAsyncQueryableExecuter>();
				var workflow = workerContext.ServiceProvider.GetRequiredService<LeaveYearEndSettlementWorkflow>();

				List<Guid> yearIds;
				using (var selection = unitOfWorkManager.Begin(requiresNew: true, isTransactional: false))
				{
					var today = DateTime.Today;
					var years = await academicYearRepository.GetQueryableAsync();
					var runs = await runRepository.GetQueryableAsync();
					yearIds = await asyncExecuter.ToListAsync(years
						.Where(year => year.EndDate.Date < today && !runs.Any(run =>
							run.AcademicYearId == year.Id && run.Status == LeaveYearEndSettlementRunStatus.Finalized))
						.OrderByDescending(year => year.EndDate)
						.ThenBy(year => year.Id)
						.Select(year => year.Id)
						.Take(3));
					await selection.CompleteAsync();
				}

				foreach (var yearId in yearIds)
				{
					using var refresh = unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
					await workflow.PreviewAsync(yearId, summaryOnly: true);
					await refresh.CompleteAsync();
					processed++;
				}
			}
			if (processed > 0)
			{
				logger.LogInformation(
					"LeaveYearEndSettlementPreviewWorker: refreshed {Count} draft leave year-end settlement run(s).",
					processed);
			}
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "LeaveYearEndSettlementPreviewWorker: failed to refresh draft settlements.");
		}
	}
}
