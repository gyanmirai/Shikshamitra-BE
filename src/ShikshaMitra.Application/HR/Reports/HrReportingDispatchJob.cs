using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Reports;

// Existing ABP deliveries can still request a turn while old worker queues drain.
public sealed class HrReportingDispatchArgs { }

public class HrReportingDispatchJob(IHrReportingQueue queue, IUnitOfWorkManager units, ICurrentTenant tenant,
	IServiceScopeFactory scopes)
	: AsyncBackgroundJob<HrReportingDispatchArgs>, ITransientDependency
{
	public override Task ExecuteAsync(HrReportingDispatchArgs args) => DispatchAsync();

	public async Task<bool> DispatchAsync()
	{
		using var host = tenant.Change(null);
		using var dispatch = units.Begin(requiresNew: true, isTransactional: false);
		var dispatched = await queue.TryDispatchAsync(ExecuteWorkAsync);
		await dispatch.CompleteAsync();
		return dispatched;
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

public class HrReportingAdmission(IHrReportingQueue queue) : ITransientDependency
{
	public async Task EnqueueAsync(Guid? tenantId)
	{
		if (!await queue.TryAdmitAsync(tenantId))
			throw HrReportingEngine.Invalid("Four reports are already waiting for this school. Please try again shortly.");
	}
}
