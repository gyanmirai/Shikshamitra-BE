using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RequestLocalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ShikshaMitra.Diagnostics;

// Build the normal host-wide language options and route matcher independently.
// Neither task gates readiness or authenticates a user.
public sealed class HttpPipelinePreparation(IServiceScopeFactory scopes, ILogger<HttpPipelinePreparation> logger)
	: BackgroundService
{
	private readonly TaskCompletionSource<RequestDelegate> _routing = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private HttpContext? _probe;

	public void UseRouting(IApplicationBuilder app)
	{
		if (Environment.ProcessorCount == 1)
		{
			app.UseRouting();
			return;
		}

		// Capture the actual middleware when ASP.NET builds the pipeline. Only the
		// locally created context stops after matching. No request fields select it.
		app.Use(next =>
		{
			_routing.TrySetResult(next);
			return next;
		});
		app.UseRouting();
		app.Use(next => context => ReferenceEquals(context, _probe) ? Task.CompletedTask : next(context));
	}

	protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
		Environment.ProcessorCount == 1
			? Task.CompletedTask
			: Task.WhenAll(Task.Run(() => PrepareRoutingAsync(stoppingToken), stoppingToken),
				PrepareLocalizationAsync(stoppingToken));

	private async Task PrepareRoutingAsync(CancellationToken token)
	{
		try
		{
			var route = await _routing.Task.WaitAsync(token);
			token.ThrowIfCancellationRequested();
			await using var scope = scopes.CreateAsyncScope();
			var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = token };
			context.Request.Method = HttpMethods.Options;
			context.Request.Path = "/" + Guid.NewGuid().ToString("N");
			_probe = context;
			await route(context);
		}
		catch (Exception e) when (e is not OperationCanceledException || !token.IsCancellationRequested)
		{
			logger.LogWarning("Route preparation failed ({ExceptionType}).", e.GetType().Name);
		}
		finally
		{
			_probe = null;
		}
	}

	private async Task PrepareLocalizationAsync(CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		try
		{
			// The provider owns synchronization, retries and language change invalidation.
			await using var scope = scopes.CreateAsyncScope();
			var provider = scope.ServiceProvider.GetRequiredService<IAbpRequestLocalizationOptionsProvider>();
			await provider.GetLocalizationOptionsAsync();
		}
		catch (Exception e) when (e is not OperationCanceledException || !token.IsCancellationRequested)
		{
			logger.LogWarning("Localization preparation failed ({ExceptionType}).", e.GetType().Name);
		}
	}
}
