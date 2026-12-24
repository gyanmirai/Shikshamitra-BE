using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Reports;

// One durable notification per accepted request. Pick the school when capacity is available,
// not when the notification enters an ABP worker's local batch.
public sealed class HrReportingDispatchArgs { }

public class HrReportingDispatchJob(IHrReportingQueue queue, IUnitOfWorkManager units, ICurrentTenant tenant,
	IBackgroundJobManager jobs, IServiceScopeFactory scopes)
	: AsyncBackgroundJob<HrReportingDispatchArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(HrReportingDispatchArgs args)
	{
		using var host = tenant.Change(null);
		using var dispatch = units.Begin(requiresNew: true, isTransactional: false);
		if (!await queue.TryDispatchAsync(ExecuteWorkAsync))
			await jobs.EnqueueAsync(args, delay: TimeSpan.FromSeconds(2));
		await dispatch.CompleteAsync();
	}

	private async Task ExecuteWorkAsync(HrReportingWork work)
	{
		using var scope = scopes.CreateScope();
		var services = scope.ServiceProvider;
		if (work.Format != null)
			await services.GetRequiredService<HrReportingRenderJob>().ExecuteAsync(new()
				{ RunId = work.RunId, TenantId = work.TenantId, Format = work.Format });
		else if (work.IsTable)
			await services.GetRequiredService<HrTableExportJob>().ExecuteAsync(new()
				{ RunId = work.RunId, TenantId = work.TenantId, AttemptId = work.AttemptId });
		else
			await services.GetRequiredService<HrReportingRunJob>().ExecuteAsync(new()
				{ RunId = work.RunId, TenantId = work.TenantId, AttemptId = work.AttemptId });
	}
}

public class HrReportingAdmission(IHrReportingQueue queue, IBackgroundJobManager jobs) : ITransientDependency
{
	public async Task EnqueueAsync(Guid? tenantId)
	{
		if (!await queue.HasCapacityAsync(tenantId))
			throw HrReportingEngine.Invalid("Four reports are already waiting for this school. Please try again shortly.");
		await jobs.EnqueueAsync(new HrReportingDispatchArgs());
	}
}
