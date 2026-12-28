using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
		var limits = services.GetRequiredService<IOptions<AttendanceMailQueueOptions>>().Value;
		var capacity = limits.MaxMessagesPerPass;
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
				.Select(g => new Backlog(g.Key, g.LongCount(), g.Min(x => x.DueAt!.Value))).Take(capacity + 1);
			schools = await services.GetRequiredService<IAsyncQueryableExecuter>().ToListAsync(query, token);
			await read.CompleteAsync(token);
		}

		Guid? next = schools.Count > capacity ? schools[capacity - 1].School : null;
		if (next.HasValue) schools.RemoveAt(capacity);
		if (schools.Count == 0) return (null, afterSchool.HasValue);
		var slots = Schedule(schools, capacity);
		var transport = services.GetRequiredService<IAttendanceMailQueue>();
		var logger = services.GetRequiredService<ILogger<AttendanceMailWorker>>();
		logger.LogInformation("Attendance email planned {Slots} claims across {Schools} schools. Oldest due age in this window {AgeSeconds}s.",
			slots.Count, schools.Count, (long)(cutoff - schools.Min(x => x.Oldest)).TotalSeconds);
		var failed = new ConcurrentDictionary<Guid, byte>();
		var full = 0;
		var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = limits.MaxConcurrency };
		await Parallel.ForEachAsync(Batches(slots, cutoff), options, async (batch, cancellation) =>
		{
			if (Volatile.Read(ref full) != 0 || failed.ContainsKey(batch.SchoolId)) return;
			try
			{
				if (!await transport.TryEnqueueAsync(batch, cancellation))
					Interlocked.Exchange(ref full, 1);
			}
			catch (Exception error) when (!cancellation.IsCancellationRequested)
			{
				// Do not hammer a failed claim with the remaining slots for this school.
				if (failed.TryAdd(batch.SchoolId, 0)) logger.LogWarning(
					"Attendance email for school {SchoolId} could not complete ({FailureType}). The next run will check its saved state.",
					batch.SchoolId, error.GetType().Name);
			}
		});
		if (full != 0)
		{
			logger.LogWarning("Attendance email queue is full. Pending work will be checked after the idle interval.");
			return (next, false);
		}
		return (next, next.HasValue || afterSchool.HasValue || slots.Count == capacity && failed.Count < schools.Count);
	}

	private static List<Guid> Schedule(List<Backlog> schools, int capacity)
	{
		// Give every school one turn before offering another, then redistribute unused capacity.
		var active = new Queue<Backlog>(schools.OrderBy(x => x.Oldest));
		var slots = new List<Guid>(capacity);
		while (slots.Count < capacity && active.TryDequeue(out var item))
		{
			slots.Add(item.School);
			if (item.Count > 1) active.Enqueue(item with { Count = item.Count - 1 });
		}
		return slots;
	}

	private static IEnumerable<AttendanceMailBatch> Batches(List<Guid> slots, DateTime cutoff)
	{
		var plans = slots.GroupBy(x => x).Select(group => (School: group.Key, Count: group.Count())).ToArray();
		const int batchSize = AttendanceMailBatch.MaxSize;
		for (var offset = 0; offset < slots.Count; offset += batchSize)
			foreach (var plan in plans)
				if (plan.Count > offset)
					yield return new AttendanceMailBatch(plan.School, cutoff, Math.Min(batchSize, plan.Count - offset));
	}
}
