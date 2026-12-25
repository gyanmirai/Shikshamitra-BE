using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShikshaMitra.HR.Reports;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BackgroundWorkers;

namespace ShikshaMitra.BackgroundWorkers;

public sealed class HrReportingWakeupWorker(IServiceScopeFactory scopes,
	IOptions<AbpBackgroundJobOptions> jobs, IOptions<AbpBackgroundWorkerOptions> workers,
	ILogger<HrReportingWakeupWorker> logger) : BackgroundService
{
	// A single signal is enough. The report rows are durable and the dispatcher drains all eligible schools.
	private readonly Channel<bool> _pending = Channel.CreateBounded<bool>(1);

	protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
		jobs.Value.IsJobExecutionEnabled && workers.Value.IsEnabled
			? Task.WhenAll(ListenAsync(stoppingToken), DrainAsync(stoppingToken))
			: Task.CompletedTask;

	private async Task ListenAsync(CancellationToken token)
	{
		while (!token.IsCancellationRequested)
		{
			try
			{
				await using var scope = scopes.CreateAsyncScope();
				var queue = scope.ServiceProvider.GetRequiredService<IHrReportingQueue>();
				await queue.ListenAsync(() => _pending.Writer.TryWrite(true), token);
			}
			catch (Exception error) when (!token.IsCancellationRequested)
			{
				logger.LogWarning("HR report listener unavailable ({Type}). Checking queued work before reconnecting.", error.GetType().Name);
				_pending.Writer.TryWrite(true);
				await Task.Delay(TimeSpan.FromSeconds(5), token);
			}
		}
	}

	private async Task DrainAsync(CancellationToken token)
	{
		await foreach (var _ in _pending.Reader.ReadAllAsync(token))
		{
			try
			{
				while (!token.IsCancellationRequested)
				{
					await using var scope = scopes.CreateAsyncScope();
					var dispatcher = scope.ServiceProvider.GetRequiredService<HrReportingDispatchJob>();
					if (!await dispatcher.DispatchAsync()) break;
				}
			}
			catch (Exception error) when (!token.IsCancellationRequested)
			{
				logger.LogWarning(error, "HR report dispatch failed. Queued work will be checked again.");
				await Task.Delay(TimeSpan.FromSeconds(2), token);
				_pending.Writer.TryWrite(true);
			}
		}
	}
}
