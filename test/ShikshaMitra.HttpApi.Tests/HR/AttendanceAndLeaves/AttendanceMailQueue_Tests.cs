using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ShikshaMitra.BackgroundWorkers;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceMailQueue_Tests
{
	[Fact]
	public void Serialized_batch_contains_only_school_cutoff_and_limit()
	{
		var batch = new AttendanceMailBatch(Guid.NewGuid(), DateTime.UtcNow, AttendanceMailBatch.MaxSize);
		var json = JsonSerializer.SerializeToElement(batch);
		json.EnumerateObject().Select(p => p.Name).Order().ShouldBe(new[] { "CutoffUtc", "Limit", "SchoolId" });
		json.Deserialize<AttendanceMailBatch>().ShouldBe(batch);
	}

	[Fact]
	public void Invalid_school_cutoff_and_batch_limits_are_rejected()
	{
		var school = Guid.NewGuid();
		var now = DateTime.UtcNow;
		Should.Throw<ArgumentException>(() => new AttendanceMailBatch(Guid.Empty, now, 1));
		Should.Throw<ArgumentException>(() => new AttendanceMailBatch(school, default, 1));
		Should.Throw<ArgumentException>(() => new AttendanceMailBatch(school, now.ToLocalTime(), 1));
		Should.Throw<ArgumentOutOfRangeException>(() => new AttendanceMailBatch(school, now, 0));
		Should.Throw<ArgumentOutOfRangeException>(() => new AttendanceMailBatch(school, now, 11));
	}

	[Fact]
	public async Task Cancelled_local_batch_stops_before_resolving_any_school_services()
	{
		var services = new ServiceCollection();
		services.AddSingleton<AttendanceMailBatchHandler>();
		services.AddAttendanceMailQueue(new ConfigurationBuilder().Build());
		await using var provider = services.BuildServiceProvider();
		var limits = provider.GetRequiredService<IOptions<AttendanceMailQueueOptions>>().Value;
		limits.MaxMessagesPerPass.ShouldBe(100);
		limits.MaxConcurrency.ShouldBe(4);
		var queue = provider.GetRequiredService<IAttendanceMailQueue>();
		var batch = new AttendanceMailBatch(Guid.NewGuid(), DateTime.UtcNow, 1);
		await Should.ThrowAsync<OperationCanceledException>(() => queue.TryEnqueueAsync(batch, new CancellationToken(true)));
	}

	[Theory]
	[InlineData("MaxMessagesPerPass", "0")]
	[InlineData("MaxMessagesPerPass", "101")]
	[InlineData("MaxConcurrency", "0")]
	[InlineData("MaxConcurrency", "5")]
	public void Invalid_worker_limits_fail_validation(string setting, string value)
	{
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			[$"AttendanceMail:{setting}"] = value
		}).Build();
		var services = new ServiceCollection();
		services.AddAttendanceMailQueue(config);
		using var provider = services.BuildServiceProvider();
		var validation = provider.GetRequiredService<IStartupValidator>();
		Should.Throw<OptionsValidationException>(() => validation.Validate()).Message.ShouldContain(setting);
	}
}
