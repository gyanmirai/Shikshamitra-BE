using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Channels;
using System.Threading.Tasks;
using Autofac.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Common.Middleware;
using ShikshaMitra.Diagnostics;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Middleware;

public class ApiMvcTiming_Tests
{
	[Theory]
	[InlineData("Production", "true")]
	[InlineData("Staging", "true")]
	[InlineData("Development", null)]
	[InlineData("Development", "invalid")]
	[InlineData("Development", "false")]
	public async Task Only_explicit_local_runs_register_the_probe(string environment, string? option)
	{
		await using var app = await StartAsync(new Capture(), environment, option);
		app.Services.GetService<ApiMvcTiming>().ShouldBeNull();
		using var client = app.GetTestClient();
		(await client.GetStringAsync("/api/phase-test?value=42")).ShouldBe("42");
	}

	[Fact]
	public async Task Intervals_sum_to_completion_without_counting_header_start_or_nested_filters_twice()
	{
		var capture = new Capture();
		await using var app = await StartAsync(capture);
		using var client = app.GetTestClient();
		using var response = await client.GetAsync("/api/phase-test?value=42");
		(await response.Content.ReadAsStringAsync()).ShouldBe("42");
		string.Join(",", response.Headers.GetValues("Server-Timing")).ShouldNotContain("mvc");
		var sample = await capture.NextAsync();
		var intervals = new[] { "ToEndpointMs", "ToMvcMs", "BeforeFactoryMs", "ActivationMs", "BindingMs",
			"ActionFiltersMs", "MethodMs", "ToResultMs", "ResultMs", "MvcExitMs", "TailMs" };
		var sum = intervals.Sum(name => sample[name].ShouldBeOfType<double>());
		sum.ShouldBe((double)sample["CompletionMs"]!, 0.001);
		((double)sample["ResponseStartMs"]!).ShouldBeLessThanOrEqualTo((double)sample["CompletionMs"]!);
	}

	[Fact]
	public async Task Started_response_with_pending_body_has_no_completion_sample()
	{
		var capture = new Capture();
		await using var app = await StartAsync(capture);
		using var client = app.GetTestClient();
		var gate = app.Services.GetRequiredService<TaskCompletionSource>();
		try
		{
			using var response = await client.GetAsync("/api/phase-test/stream", HttpCompletionOption.ResponseHeadersRead);
			capture.Records.Reader.TryRead(out _).ShouldBeFalse();
			gate.SetResult();
			(await response.Content.ReadAsStringAsync()).ShouldBe("firstlast");
			var sample = await capture.NextAsync();
			((double)sample["ResponseStartMs"]!).ShouldBeLessThan((double)sample["CompletionMs"]!);
			sample["ResultMs"].ShouldNotBeNull();
		}
		finally
		{
			gate.TrySetResult();
		}
	}

	[Fact]
	public async Task Overlapping_requests_keep_only_reached_phases_and_preserve_status_and_headers()
	{
		var capture = new Capture();
		await using var app = await StartAsync(capture);
		using var client = app.GetTestClient();
		client.DefaultRequestHeaders.Add("Authorization", "Bearer private-header");
		var requests = new[] { ("?value=42", 200), ("?value=private-query", 400), ("/private-denied", 403), ("/error", 500) };
		await Task.WhenAll(Enumerable.Range(0, 4).SelectMany(_ => requests).Select(async item =>
		{
			using var response = await client.GetAsync("/api/phase-test" + item.Item1);
			((int)response.StatusCode).ShouldBe(item.Item2);
			response.Headers.Contains("Server-Timing").ShouldBeTrue();
		}));
		var samples = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => capture.NextAsync()));
		foreach (var (_, status) in requests)
		{
			var matching = samples.Where(s => (int)s["Status"]! == status).ToArray();
			matching.Length.ShouldBe(4);
			foreach (var sample in matching)
			{
				if (status is 400 or 403) sample["MethodMs"].ShouldBeNull();
				if (status == 403) sample["ActivationMs"].ShouldBeNull();
				else sample["ActivationMs"].ShouldNotBeNull();
				if (status == 500) sample["ResultMs"].ShouldBeNull();
				if (status == 200) sample["MethodMs"].ShouldNotBeNull();
				string.Join(" ", sample.Values).ShouldNotContain("private-");
			}
		}
		capture.Records.Reader.TryRead(out _).ShouldBeFalse();
	}

	[Fact]
	public async Task Only_the_first_500_api_requests_are_sampled_and_payroll_headers_are_preserved()
	{
		var capture = new Capture();
		await using var app = await StartAsync(capture);
		using var client = app.GetTestClient();
		using var other = await client.GetAsync("/outside-api");
		using var payroll = await client.GetAsync("/api/payroll/run/previews/current?month=private-month");
		(await payroll.Content.ReadAsStringAsync()).ShouldBe("private-month");
		var header = string.Join(",", payroll.Headers.GetValues("Server-Timing"));
		header.Split("payroll-mvc-controller-activation;dur=").Length.ShouldBe(2);
		var record = await capture.NextAsync();
		record["ActivationMs"].ShouldNotBeNull();
		string.Join(" ", record.Values).ShouldNotContain("private-month");

		for (var i = 1; i <= 500; i++)
		{
			using var response = await client.GetAsync("/api/phase-test/private-denied");
			response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			if (i < 500) (await capture.NextAsync())["Status"].ShouldBe(403);
		}
		capture.Records.Reader.TryRead(out _).ShouldBeFalse();
	}

	[Fact]
	public async Task Failed_activation_does_not_claim_binding_or_method_time()
	{
		var capture = new Capture();
		await using var app = await StartAsync(capture);
		using var client = app.GetTestClient();
		using var response = await client.GetAsync("/api/phase-test/activation-error");
		response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
		var sample = await capture.NextAsync();
		sample["ActivationMs"].ShouldNotBeNull();
		sample["BindingMs"].ShouldBeNull();
		sample["MethodMs"].ShouldBeNull();
		sample["ResultMs"].ShouldBeNull();
	}

	private static async Task<WebApplication> StartAsync(Capture capture, string environment = "Development", string? option = "true")
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
		builder.WebHost.UseTestServer();
		builder.Logging.ClearProviders();
		builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
		builder.Services.AddControllers().AddApplicationPart(typeof(PhaseTestController).Assembly);
		builder.Services.AddSingleton(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
		builder.Services.AddSingleton<ILogger<ApiMvcTiming>>(capture);
		builder.Services.AddHostedService<ApiRequestTimingObserver>();
		builder.Configuration["PerformanceDiagnostics:MeasureMvcPhases"] = option;
		ApiMvcTiming.Configure(builder);
		var app = builder.Build();
		var probe = app.Services.GetService<ApiMvcTiming>();
		probe?.UseTiming(app);
		app.UseMiddleware<ApiRequestTimingMiddleware>();
		app.UseRouting();
		app.Use(async (context, next) =>
		{
			if (context.Request.Path == "/api/phase-test/private-denied")
			{
				context.Response.StatusCode = 403;
				return;
			}
			try { await next(context); }
			catch (InvalidOperationException e) when (e.Message == "private-error")
			{
				context.Response.StatusCode = 500;
				await context.Response.WriteAsync("failed");
			}
		});
		probe?.BeforeEndpoint(app);
		app.MapControllers();
		await app.StartAsync();
		return app;
	}

	private sealed class Capture : ILogger<ApiMvcTiming>
	{
		public Channel<Dictionary<string, object?>> Records { get; } = Channel.CreateUnbounded<Dictionary<string, object?>>();
		public Task<Dictionary<string, object?>> NextAsync() =>
			Records.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
		public bool IsEnabled(LogLevel level) => true;
		public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
			=> Records.Writer.TryWrite(((IEnumerable<KeyValuePair<string, object?>>)(object)state!).ToDictionary());
	}
}

[ApiController]
[Route("api/phase-test")]
public sealed class PhaseTestController(TaskCompletionSource gate) : ControllerBase
{
	[HttpGet]
	public int Get([FromQuery] int value) => value;

	[HttpGet("error")]
	public IActionResult Fail() => throw new InvalidOperationException("private-error");

	[HttpGet("stream")]
	public IActionResult Stream() => new StreamingResult(gate);

	private sealed class StreamingResult(TaskCompletionSource gate) : IActionResult
	{
		public async Task ExecuteResultAsync(ActionContext context)
		{
			await context.HttpContext.Response.WriteAsync("first");
			await gate.Task.WaitAsync(TimeSpan.FromSeconds(10));
			await context.HttpContext.Response.WriteAsync("last");
		}
	}
}

[ApiController]
public sealed class FailedActivationTestController : ControllerBase
{
	public FailedActivationTestController() => throw new InvalidOperationException("private-error");

	[HttpGet("/api/phase-test/activation-error")]
	public IActionResult Get() => Ok();
}
