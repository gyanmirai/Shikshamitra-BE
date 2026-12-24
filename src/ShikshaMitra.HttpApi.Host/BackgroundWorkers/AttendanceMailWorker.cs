using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.BackgroundWorkers;

public class AttendanceMailWorker : AsyncPeriodicBackgroundWorkerBase
{
	public AttendanceMailWorker(AbpAsyncTimer timer, IServiceScopeFactory scopes) : base(timer, scopes) => Timer.Period = 15_000;

	protected override Task DoWorkAsync(PeriodicBackgroundWorkerContext context) =>
		RunOnceAsync(context.ServiceProvider, context.CancellationToken);

	public static async Task RunOnceAsync(IServiceProvider services, CancellationToken token)
	{
		var repository = services.GetRequiredService<IRepository<NotificationInfo, Guid>>();
		(Guid Id, Guid School)[] due;
		using (var read = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false))
		using (services.GetRequiredService<IDataFilter>().Disable<IMultiTenant>())
		{
			var now = services.GetRequiredService<IClock>().Now.ToUniversalTime();
			var queue = await repository.GetQueryableAsync();
			var rows = await services.GetRequiredService<IAsyncQueryableExecuter>().ToListAsync(queue
				.Where(x => x.TenantId.HasValue && x.DueAt <= now)
				.OrderBy(x => x.DueAt).ThenBy(x => x.TenantId).ThenBy(x => x.Id)
				.Select(x => new { x.Id, School = x.TenantId!.Value }).Take(100), token);
			due = rows.Select(x => (x.Id, x.School)).ToArray();
			await read.CompleteAsync(token);
		}

		var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 };
		await Parallel.ForEachAsync(due, options, async (row, cancellation) =>
		{
			try
			{
				await using var scope = services.CreateAsyncScope();
				var provider = scope.ServiceProvider;
				using var school = provider.GetRequiredService<ICurrentTenant>().Change(row.School);
				await provider.GetRequiredService<AttendanceMailDispatcher>().DispatchAsync(row.Id, cancellation);
			}
			catch (Exception error) when (!cancellation.IsCancellationRequested)
			{
				services.GetRequiredService<ILogger<AttendanceMailWorker>>().LogWarning(
					"Attendance email {RequestId} could not complete ({FailureType}). The next run will check its saved state.",
					row.Id, error.GetType().Name);
			}
		});
	}
}
