using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Autofac;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ShikshaMitra.Diagnostics;

/// <summary>Local MVC measurements. Never capture arguments, results, request values or exception details.</summary>
public sealed class ApiMvcTiming : IObserver<KeyValuePair<string, object?>>, IDisposable
{
	private readonly ILogger<ApiMvcTiming> _logger;
	private readonly IDisposable _subscription;
	private long _requests;

	public static void Configure(WebApplicationBuilder builder)
	{
		if (!builder.Environment.IsDevelopment() ||
			!bool.TryParse(builder.Configuration["PerformanceDiagnostics:MeasureMvcPhases"], out var enabled) || !enabled)
			return;

		builder.Host.ConfigureContainer<ContainerBuilder>(container =>
			container.RegisterDecorator<TimedFactoryProvider, IControllerFactoryProvider>());
		builder.Services.AddSingleton<ApiMvcTiming>();
	}

	public ApiMvcTiming(DiagnosticListener listener, ILogger<ApiMvcTiming> logger)
	{
		_logger = logger;
		// Subscribe only to this host's listener. MVC also emits legacy method events.
		_subscription = listener.Subscribe(this, name => name is
			BeforeActionEventData.EventName or AfterActionEventData.EventName or
			BeforeActionFilterOnActionExecutingEventData.EventName or BeforeActionFilterOnActionExecutionEventData.EventName or
			BeforeControllerActionMethodEventData.EventName or AfterControllerActionMethodEventData.EventName or
			BeforeActionResultEventData.EventName or AfterActionResultEventData.EventName);
	}

	public void UseTiming(IApplicationBuilder app) => app.Use(next => context =>
	{
		if (context.Request.Path.StartsWithSegments("/api") && Interlocked.Increment(ref _requests) <= 500)
		{
			var sample = new Sample();
			context.Features.Set(sample);
			context.Response.OnStarting(() =>
			{
				sample.ResponseStart = Stopwatch.GetTimestamp();
				return Task.CompletedTask;
			});
			context.Response.OnCompleted(() =>
			{
				sample.Report(_logger, context);
				return Task.CompletedTask;
			});
		}
		return next(context);
	});

	public void BeforeEndpoint(IApplicationBuilder app) => app.Use(next => context =>
	{
		if (context.Features.Get<Sample>() is { } sample) sample.Endpoint = Stopwatch.GetTimestamp();
		return next(context);
	});

	public void OnNext(KeyValuePair<string, object?> value)
	{
		var now = Stopwatch.GetTimestamp();
		switch (value.Value)
		{
			case BeforeActionEventData start when start.HttpContext.Features.Get<Sample>() is { } sample:
				sample.MvcStart = now;
				break;
			case BeforeActionFilterOnActionExecutingEventData sync when sync.ActionExecutingContext.HttpContext.Features.Get<Sample>() is { } sample:
				sample.FirstFilter ??= now;
				break;
			case BeforeActionFilterOnActionExecutionEventData asyncFilter when asyncFilter.ActionExecutingContext.HttpContext.Features.Get<Sample>() is { } sample:
				sample.FirstFilter ??= now;
				break;
			case BeforeControllerActionMethodEventData method when method.ActionContext.HttpContext.Features.Get<Sample>() is { } sample:
				sample.MethodStart = now;
				break;
			case AfterControllerActionMethodEventData method when method.ActionContext.HttpContext.Features.Get<Sample>() is { } sample:
				sample.MethodEnd = now;
				break;
			case BeforeActionResultEventData result when result.ActionContext.HttpContext.Features.Get<Sample>() is { } sample:
				sample.ResultStart = now;
				break;
			case AfterActionResultEventData result when result.ActionContext.HttpContext.Features.Get<Sample>() is { } sample:
				sample.ResultEnd = now;
				break;
			case AfterActionEventData end when end.HttpContext.Features.Get<Sample>() is { } sample:
				sample.MvcEnd = now;
				break;
		}
	}

	public void OnCompleted() { }
	public void OnError(Exception error) { }
	public void Dispose() => _subscription.Dispose();

	private sealed class TimedFactoryProvider(IControllerFactoryProvider inner) : IControllerFactoryProvider
	{
		public Func<ControllerContext, object> CreateControllerFactory(ControllerActionDescriptor descriptor)
		{
			var factory = inner.CreateControllerFactory(descriptor);
			return context =>
			{
				if (context.HttpContext.Features.Get<Sample>() is not { } sample) return factory(context);
				sample.FactoryStart = Stopwatch.GetTimestamp();
				try { return factory(context); }
				finally { sample.FactoryEnd = Stopwatch.GetTimestamp(); }
			};
		}

		public Action<ControllerContext, object>? CreateControllerReleaser(ControllerActionDescriptor descriptor) =>
			inner.CreateControllerReleaser(descriptor);

		public Func<ControllerContext, object, ValueTask>? CreateAsyncControllerReleaser(ControllerActionDescriptor descriptor) =>
			inner.CreateAsyncControllerReleaser(descriptor);
	}

	private sealed class Sample
	{
		private readonly long _start = Stopwatch.GetTimestamp();
		public long? Endpoint;
		public long? MvcStart;
		public long? FactoryStart;
		public long? FactoryEnd;
		public long? FirstFilter;
		public long? MethodStart;
		public long? MethodEnd;
		public long? ResultStart;
		public long? ResultEnd;
		public long? MvcEnd;
		public long? ResponseStart;

		public void Report(ILogger logger, HttpContext context)
		{
			var end = Stopwatch.GetTimestamp();
			var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
			logger.LogInformation("ApiMvcTiming Controller={Controller} Action={Action} Status={Status} Aborted={Aborted} " +
				"ToEndpointMs={ToEndpointMs} ToMvcMs={ToMvcMs} BeforeFactoryMs={BeforeFactoryMs} ActivationMs={ActivationMs} " +
				"BindingMs={BindingMs} ActionFiltersMs={ActionFiltersMs} MethodMs={MethodMs} ToResultMs={ToResultMs} " +
				"ResultMs={ResultMs} MvcExitMs={MvcExitMs} TailMs={TailMs} ResponseStartMs={ResponseStartMs} CompletionMs={CompletionMs}",
				action?.ControllerTypeInfo.Name, action?.MethodInfo.Name, context.Response.StatusCode, context.RequestAborted.IsCancellationRequested,
				Ms(_start, Endpoint), Ms(Endpoint, MvcStart), Ms(MvcStart, FactoryStart), Ms(FactoryStart, FactoryEnd),
				Ms(FactoryEnd, FirstFilter ?? MethodStart), Ms(FirstFilter, MethodStart), Ms(MethodStart, MethodEnd),
				Ms(MethodEnd, ResultStart), Ms(ResultStart, ResultEnd), Ms(ResultEnd, MvcEnd), Ms(MvcEnd, end),
				Ms(_start, ResponseStart), Ms(_start, end));
		}

		private static double? Ms(long? from, long? to) =>
			from.HasValue && to >= from ? Stopwatch.GetElapsedTime(from.Value, to.Value).TotalMilliseconds : null;
	}
}
