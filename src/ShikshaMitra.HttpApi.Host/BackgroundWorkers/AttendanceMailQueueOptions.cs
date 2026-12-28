using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.BackgroundWorkers;

public sealed class AttendanceMailQueueOptions
{
	public int MaxMessagesPerPass { get; set; } = 100;
	public int MaxConcurrency { get; set; } = 4;
}

public static class AttendanceMailQueueRegistration
{
	public static void AddAttendanceMailQueue(this IServiceCollection services, IConfiguration configuration)
	{
		services.AddOptions<AttendanceMailQueueOptions>()
			.Bind(configuration.GetSection("AttendanceMail"))
			.Validate(x => x.MaxMessagesPerPass is >= 1 and <= 100,
				"AttendanceMail:MaxMessagesPerPass must be between 1 and 100.")
			.Validate(x => x.MaxConcurrency is >= 1 and <= 4,
				"AttendanceMail:MaxConcurrency must be between 1 and 4.")
			.ValidateOnStart();
		services.TryAddSingleton<IAttendanceMailQueue, LocalAttendanceMailQueue>();
	}

	// PostgreSQL already holds the durable queue. Await each batch on the background
	// worker so its parallelism limit also bounds SMTP without a second in-memory queue.
	private sealed class LocalAttendanceMailQueue(AttendanceMailBatchHandler handler) : IAttendanceMailQueue
	{
		public async Task<bool> TryEnqueueAsync(AttendanceMailBatch batch, CancellationToken token)
		{
			await handler.HandleAsync(batch, token);
			return true;
		}
	}
}
