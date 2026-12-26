using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.BackgroundWorkers;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceMailPostgres_Tests
{
	private sealed class RecordingQueue : IAttendanceMailQueue
	{
		public bool Full { get; set; }
		public Guid? FailingSchool { get; set; }
		public ConcurrentQueue<AttendanceMailBatch> Requests { get; } = new();

		public Task<bool> TryEnqueueAsync(AttendanceMailBatch batch, CancellationToken token)
		{
			token.ThrowIfCancellationRequested();
			Requests.Enqueue(batch);
			if (batch.SchoolId == FailingSchool) throw new TimeoutException();
			return Task.FromResult(!Full);
		}
	}

	private sealed partial class Scenario
	{
		private async Task CheckQueueHandoffAsync(DateOnly date, LoopbackSmtpMailbox mailbox, IServiceProvider second)
		{
			var queue = new RecordingQueue { Full = true };
			using var attached = new AttachedFactory();
			using var publisher = attached.WithWebHostBuilder(builder =>
			{
				ConfigureMailbox(builder, mailbox.Configuration);
				builder.ConfigureTestServices(services =>
				{
					services.Replace(ServiceDescriptor.Singleton<IAttendanceMailQueue>(queue));
					services.Configure<AttendanceMailQueueOptions>(limits =>
					{
						limits.MaxConcurrency = 1;
						limits.MaxMessagesPerPass = 13;
					});
				});
			});
			using var scope = publisher.Services.CreateScope();
			// The older school's remaining backlog and this school's one due retry share the pass.
			var paused = await AttendanceMailWorker.RunOnceAsync(scope.ServiceProvider, default);
			paused.Busy.ShouldBeFalse();
			var olderSchool = queue.Requests.Single().SchoolId;

			// Stop offering this school's remaining batches after an ambiguous publish.
			queue.Full = false;
			queue.FailingSchool = olderSchool;
			queue.Requests.Clear();
			await AttendanceMailWorker.RunOnceAsync(scope.ServiceProvider, default);
			queue.Requests.Count(x => x.SchoolId == olderSchool).ShouldBe(1);
			queue.Requests.Count(x => x.SchoolId != olderSchool).ShouldBe(1);

			// Drop the accepted signal. The next poll can still recover the pending email.
			queue.FailingSchool = null;
			queue.Requests.Clear();
			var resumed = await AttendanceMailWorker.RunOnceAsync(scope.ServiceProvider, default);
			resumed.Busy.ShouldBeTrue();
			queue.Requests.Sum(x => x.Limit).ShouldBe(13);
			var batch = queue.Requests.Single(x => x.SchoolId == Guid.Parse(TestAuthHandler.TestTenantId));
			batch.Limit.ShouldBe(1);
			(await FindAsync(date)).DeliveryStatus.ShouldBe("PENDING");
			mailbox.Accepted.Count.ShouldBe(1);

			// Separate consumers can receive the same signal with no ambient school context.
			var payload = JsonSerializer.Serialize(batch);
			var first = Factory.Services.GetRequiredService<AttendanceMailBatchHandler>();
			var peer = second.GetRequiredService<AttendanceMailBatchHandler>();
			var tenant = second.GetRequiredService<ICurrentTenant>();
			var previous = tenant.Id;
			await Task.WhenAll(first.HandleAsync(batch, default),
				peer.HandleAsync(JsonSerializer.Deserialize<AttendanceMailBatch>(payload)!, default));
			tenant.Id.ShouldBe(previous);
			await peer.HandleAsync(batch, default);
			(await FindAsync(date)).DeliveryStatus.ShouldBe("ACCEPTED");
			mailbox.Accepted.Count.ShouldBe(2);
		}
	}
}
