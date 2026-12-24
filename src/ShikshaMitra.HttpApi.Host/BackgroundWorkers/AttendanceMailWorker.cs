using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
	private const int Capacity = 100;
	private const int IdleInterval = 15_000;
	private Guid? _afterSchool;
	private sealed record Backlog(Guid School, long Count, DateTime Oldest);

	public AttendanceMailWorker(AbpAsyncTimer timer, IServiceScopeFactory scopes) : base(timer, scopes) => Timer.Period = IdleInterval;

	protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext context)
	{
		var result = await RunOnceAsync(context.ServiceProvider, context.CancellationToken, _afterSchool);
		_afterSchool = result.AfterSchool;
		Timer.Period = result.Busy ? 1_000 : IdleInterval;
	}

	public static async Task<(Guid? AfterSchool, bool Busy)> RunOnceAsync(
		IServiceProvider services, CancellationToken token, Guid? afterSchool = null)
	{
		var cutoff = services.GetRequiredService<IClock>().Now.ToUniversalTime();
		var repository = services.GetRequiredService<IRepository<NotificationInfo, Guid>>();
		List<Backlog> schools;
		using (var read = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false))
		using (services.GetRequiredService<IDataFilter>().Disable<IMultiTenant>())
		{
			// Only scheduling metadata crosses school boundaries. Select each row under its own tenant.
			var queue = (await repository.GetQueryableAsync()).Where(x => x.TenantId.HasValue && x.DueAt <= cutoff);
			if (afterSchool is Guid cursor) queue = queue.Where(x => x.TenantId!.Value.CompareTo(cursor) > 0);
			var query = queue.GroupBy(x => x.TenantId!.Value).OrderBy(g => g.Key)
				.Select(g => new Backlog(g.Key, g.LongCount(), g.Min(x => x.DueAt!.Value))).Take(Capacity + 1);
			schools = await services.GetRequiredService<IAsyncQueryableExecuter>().ToListAsync(query, token);
			await read.CompleteAsync(token);
		}

		Guid? next = schools.Count > Capacity ? schools[Capacity - 1].School : null;
		if (next.HasValue) schools.RemoveAt(Capacity);
		var slots = Schedule(schools);
		var logger = services.GetRequiredService<ILogger<AttendanceMailWorker>>();
		if (slots.Count > 0)
			logger.LogInformation("Attendance email scheduled {Slots} claims across {Schools} schools. Oldest due age in this window {AgeSeconds}s.",
				slots.Count, schools.Count, (long)(cutoff - schools.Min(x => x.Oldest)).TotalSeconds);
		var failed = new ConcurrentDictionary<Guid, byte>();
		var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 };
		await Parallel.ForEachAsync(Batches(slots), options, async (batch, cancellation) =>
		{
			var (schoolId, count) = batch;
			if (failed.ContainsKey(schoolId)) return;
			try
			{
				await using var scope = services.CreateAsyncScope();
				var provider = scope.ServiceProvider;
				using var school = provider.GetRequiredService<ICurrentTenant>().Change(schoolId);
				await provider.GetRequiredService<AttendanceMailDispatcher>().DispatchNextAsync(cutoff, count, cancellation);
			}
			catch (Exception error) when (!cancellation.IsCancellationRequested)
			{
				// Do not hammer a failed claim with the remaining slots for this school.
				if (failed.TryAdd(schoolId, 0)) logger.LogWarning(
					"Attendance email for school {SchoolId} could not complete ({FailureType}). The next run will check its saved state.",
					schoolId, error.GetType().Name);
			}
		});
		return (next, next.HasValue || afterSchool.HasValue || slots.Count == Capacity && failed.Count < schools.Count);
	}

	private static List<Guid> Schedule(List<Backlog> schools)
	{
		// Give every school one turn before offering another, then redistribute unused capacity.
		var active = new Queue<Backlog>(schools.OrderBy(x => x.Oldest));
		var slots = new List<Guid>(Capacity);
		while (slots.Count < Capacity && active.TryDequeue(out var item))
		{
			slots.Add(item.School);
			if (item.Count > 1) active.Enqueue(item with { Count = item.Count - 1 });
		}
		return slots;
	}

	private static IEnumerable<(Guid School, int Count)> Batches(List<Guid> slots)
	{
		var plans = slots.GroupBy(x => x).Select(group => (School: group.Key, Count: group.Count())).ToArray();
		const int batchSize = 10;
		for (var offset = 0; offset < Capacity; offset += batchSize)
			foreach (var plan in plans)
				if (plan.Count > offset)
					yield return (plan.School, Math.Min(batchSize, plan.Count - offset));
	}
}
