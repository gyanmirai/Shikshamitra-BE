using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Application.Communication;
using Shouldly;
using Xunit;

namespace ShikshaMitra.CommunicationTests;

public class AnnouncementEmailBatchJob_Tests
{
	[Fact]
	public void Queued_email_html_round_trips_and_legacy_payloads_still_deserialize()
	{
		var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
		var payload = new AnnouncementEmailDeliveryArgs(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Notice", "Dear Parent,",
			null, "en", true, HtmlBody: "<p>Dear Parent,</p>");
		JsonSerializer.Deserialize<AnnouncementEmailDeliveryArgs>(JsonSerializer.Serialize(payload, options), options).ShouldBe(payload);
		var legacy = JsonSerializer.Serialize(new { payload.TenantId, payload.AnnouncementId, payload.AttemptId, payload.Subject,
			payload.Body, payload.LinkUrl, payload.LanguageCode, payload.IncludeDocuments }, options);
		var result = JsonSerializer.Deserialize<AnnouncementEmailDeliveryArgs>(legacy, options);
		result.ShouldNotBeNull().HtmlBody.ShouldBeNull();
		result.Body.ShouldBe(payload.Body);
	}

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
	public async Task Worker_limits_concurrency_to_five_within_each_twenty_delivery_batch()
	{
		var deliveries = CreateDeliveries(45);
		var releaseFirstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var firstBatchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var started = 0;
		var dispatch = AnnouncementEmailBatchJob.DispatchBatchesAsync(deliveries, async _ =>
		{
			if (Interlocked.Increment(ref started) == AnnouncementEmailBatchJob.MaxParallelSends) firstBatchStarted.SetResult();
			await releaseFirstBatch.Task;
		});

		try
		{
			await firstBatchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
			Volatile.Read(ref started).ShouldBe(AnnouncementEmailBatchJob.MaxParallelSends);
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
