using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Application.Communication;
using Shouldly;
using Xunit;

namespace ShikshaMitra.CommunicationTests;

public class AnnouncementEmailBatchJob_Tests
{
	[Fact]
	public void Queue_partitions_delivery_references_into_batches_of_twenty()
	{
		var deliveries = CreateDeliveries(45);

		var batches = AnnouncementEmailBatchArgs.CreateBatches(deliveries).ToArray();

		batches.Select(batch => batch.Deliveries.Length).ShouldBe([20, 20, 5]);
		batches.SelectMany(batch => batch.Deliveries).ShouldBe(deliveries);
		AnnouncementEmailBatchArgs.CreateBatches([]).ShouldBeEmpty();
	}

	[Fact]
	public async Task Worker_sends_twenty_in_parallel_and_waits_before_starting_the_next_batch()
	{
		var deliveries = CreateDeliveries(45);
		var releaseFirstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var firstBatchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var started = 0;
		var dispatch = AnnouncementEmailBatchJob.DispatchBatchesAsync(deliveries, async _ =>
		{
			if (Interlocked.Increment(ref started) == 20) firstBatchStarted.SetResult();
			await releaseFirstBatch.Task;
		});

		try
		{
			await firstBatchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
			Volatile.Read(ref started).ShouldBe(20);
			dispatch.IsCompleted.ShouldBeFalse();
		}
		finally
		{
			releaseFirstBatch.TrySetResult();
		}

		await dispatch;
		started.ShouldBe(45);
	}

	[Fact]
	public async Task Worker_attempts_each_distinct_delivery_even_if_one_fails()
	{
		var deliveries = CreateDeliveries(20);
		var started = 0;
		await Should.ThrowAsync<InvalidOperationException>(() => AnnouncementEmailBatchJob.DispatchBatchesAsync(
			deliveries.Append(deliveries[0]), delivery =>
			{
				Interlocked.Increment(ref started);
				return delivery == deliveries[0] ? Task.FromException(new InvalidOperationException("SMTP unavailable")) : Task.CompletedTask;
			}));
		started.ShouldBe(20);
	}

	private static AnnouncementEmailDeliveryReference[] CreateDeliveries(int count)
	{
		var tenant = Guid.NewGuid();
		var announcement = Guid.NewGuid();
		return Enumerable.Range(1, count).Select(_ => new AnnouncementEmailDeliveryReference(tenant, announcement, Guid.NewGuid())).ToArray();
	}
}
