using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;

/// <summary>Shared consumer for the local worker and future broker deliveries.</summary>
public sealed class AttendanceMailBatchHandler(IServiceScopeFactory scopes) : ISingletonDependency
{
	public async Task HandleAsync(AttendanceMailBatch batch, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		await using var scope = scopes.CreateAsyncScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(batch.SchoolId);
		// A publisher clock ahead of this worker must not bring a retry forward.
		var now = services.GetRequiredService<IClock>().Now.ToUniversalTime();
		var cutoff = batch.CutoffUtc < now ? batch.CutoffUtc : now;
		await services.GetRequiredService<AttendanceMailDispatcher>().DispatchNextAsync(cutoff, batch.Limit, token);
	}
}
