using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RequestLocalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ShikshaMitra.Diagnostics;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

public class HttpPipelinePreparation_Tests
{
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

	[Fact]
	public async Task Only_the_private_lookup_stops_after_matching_and_no_endpoint_is_preloaded()
	{
		using var diagnostics = new DiagnosticListener(nameof(HttpPipelinePreparation_Tests));
		var options = Substitute.For<IAbpRequestLocalizationOptionsProvider>();
		options.GetLocalizationOptionsAsync().Returns(new RequestLocalizationOptions());
		await using var root = new ServiceCollection().AddLogging().AddRouting().AddSingleton(diagnostics)
			.AddScoped(_ => options).BuildServiceProvider(validateScopes: true);
		using var worker = CreateWorker(root);
		var app = new ApplicationBuilder(root);
		var passed = 0;
		var invoked = 0;
		worker.UseRouting(app);
		app.Use(next => context =>
		{
			Interlocked.Increment(ref passed);
			return next(context);
		});
		app.UseEndpoints(routes => routes.MapGet("/known", context =>
		{
			Interlocked.Increment(ref invoked);
			return Task.CompletedTask;
		}));

		// The host can start its workers before ASP.NET finishes building the pipeline.
		await worker.StartAsync(CancellationToken.None).WaitAsync(Timeout);
		var dispatch = app.Build();
		await worker.ExecuteTask!.WaitAsync(Timeout);
		Assert.Equal(0, passed);
		Assert.Equal(0, invoked);
		await options.Received(Environment.ProcessorCount == 1 ? 0 : 1).GetLocalizationOptionsAsync();

		await using var scope = root.CreateAsyncScope();
		var probeLike = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
		probeLike.Request.Method = HttpMethods.Options;
		probeLike.Request.Path = "/" + Guid.NewGuid().ToString("N");
		await dispatch(probeLike);
		Assert.Equal(StatusCodes.Status404NotFound, probeLike.Response.StatusCode);
		var request = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
		request.Request.Method = HttpMethods.Get;
		request.Request.Path = "/known";
		await dispatch(request);
		Assert.Equal(2, passed);
		Assert.Equal(1, invoked);
	}

	[Fact]
	public async Task A_failed_options_read_does_not_block_startup_or_replace_the_provider()
	{
		if (Environment.ProcessorCount == 1) return;
		using var diagnostics = new DiagnosticListener(nameof(HttpPipelinePreparation_Tests));
		var options = Substitute.For<IAbpRequestLocalizationOptionsProvider>();
		var expected = new RequestLocalizationOptions();
		var failure = new TaskCompletionSource<RequestLocalizationOptions>(TaskCreationOptions.RunContinuationsAsynchronously);
		options.GetLocalizationOptionsAsync().Returns(
			failure.Task, Task.FromResult(expected));
		await using var root = new ServiceCollection().AddLogging().AddRouting().AddSingleton(diagnostics)
			.AddScoped(_ => options).BuildServiceProvider(validateScopes: true);
		using var worker = CreateWorker(root);
		var app = new ApplicationBuilder(root);
		worker.UseRouting(app);
		_ = app.Build();
		await worker.StartAsync(CancellationToken.None).WaitAsync(Timeout);
		failure.SetException(new InvalidOperationException());
		await worker.ExecuteTask!.WaitAsync(Timeout);
		await using var request = root.CreateAsyncScope();
		var provider = request.ServiceProvider.GetRequiredService<IAbpRequestLocalizationOptionsProvider>();
		Assert.Same(expected, await provider.GetLocalizationOptionsAsync());
	}

	[Fact]
	public async Task Shutdown_releases_a_worker_waiting_for_the_pipeline()
	{
		if (Environment.ProcessorCount == 1) return;
		var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var read = new TaskCompletionSource<RequestLocalizationOptions>(TaskCreationOptions.RunContinuationsAsynchronously);
		var options = Substitute.For<IAbpRequestLocalizationOptionsProvider>();
		options.GetLocalizationOptionsAsync().Returns(_ =>
		{
			started.SetResult();
			return read.Task;
		});
		await using var root = new ServiceCollection().AddScoped(_ => options).BuildServiceProvider(validateScopes: true);
		using var worker = CreateWorker(root);
		await worker.StartAsync(CancellationToken.None).WaitAsync(Timeout);
		await started.Task.WaitAsync(Timeout);
		var shutdown = worker.StopAsync(CancellationToken.None);
		read.SetException(new InvalidOperationException());
		await shutdown.WaitAsync(Timeout);
		Assert.True(worker.ExecuteTask!.IsCompleted);
		Assert.False(worker.ExecuteTask.IsFaulted);
	}

	private static HttpPipelinePreparation CreateWorker(IServiceProvider services) =>
		new(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<HttpPipelinePreparation>.Instance);
}
