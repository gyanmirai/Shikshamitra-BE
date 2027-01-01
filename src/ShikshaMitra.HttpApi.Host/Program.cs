using Autofac;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Events;
using ShikshaMitra.Controllers.Communication.Notifications;
using ShikshaMitra.Diagnostics;
using ShikshaMitra.Extensions;
using System;
using System.IO;
using System.Threading.Tasks;

namespace ShikshaMitra;
public class Program
{
	// WebApplicationFactory<Program> needs a non-static entry-point marker.
	public Program() { }

	public async static Task<int> Main(string[] args)
	{
		var logger = new LoggerConfiguration()
#if DEBUG
			.MinimumLevel.Debug()
#else
            .MinimumLevel.Information()
#endif
			.MinimumLevel.Override("Microsoft", LogEventLevel.Information)
			.MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
			.MinimumLevel.Override("OpenIddict", LogEventLevel.Warning)
			.MinimumLevel.Override("Volo.Abp.OpenIddict", LogEventLevel.Warning)
			.MinimumLevel.Override("Volo.Abp.Authorization", LogEventLevel.Information)
			.Filter.ByExcluding(logEvent => logEvent.Properties.ContainsKey("QueryString") &&
				logEvent.Properties.TryGetValue("Path", out var path) && path is ScalarValue { Value: string requestPath } &&
				requestPath.TrimEnd('/').Equals(WhatsAppNotificationWebhookController.RoutePath, StringComparison.OrdinalIgnoreCase))
			.Enrich.FromLogContext()
			.Filter.With<AuthenticationLogProtection>()
			.Enrich.With<AuthenticationLogProtection>()
			.Enrich.With<PublicEmployeeApplicationLogProtection>()
			.WriteTo.Async(c => c.Console());

		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WEBSITE_SITE_NAME")))
		{
			logger.WriteTo.Async(c => c.File("Logs/logs.txt"));
		}
		else if (Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } appServiceHome &&
			Path.IsPathFullyQualified(appServiceHome))
		{
			// App Service replaces the deployment directory while the previous worker shuts down.
			var logPath = Path.Combine(appServiceHome, "LogFiles", "Application", "shikshamitra-.log");
			logger.WriteTo.Async(c => c.File(logPath, rollingInterval: RollingInterval.Day,
				fileSizeLimitBytes: 10 * 1024 * 1024, rollOnFileSizeLimit: true, retainedFileCountLimit: 10, shared: true));
		}

		Log.Logger = logger.CreateLogger();

		try
		{
			Log.Information("Starting ShikshaMitra.HttpApi.Host.");
			var app = await BuildHostAsync(args);
			await app.InitializeApplicationAsync();
			await app.RunAsync();
			return 0;
		}
		catch (Exception ex)
		{
			if (ex is HostAbortedException)
			{
				throw;
			}

			Log.Fatal(ex, "Host terminated unexpectedly!");
			return 1;
		}
		finally
		{
			Log.CloseAndFlush();
		}
	}

	private static async Task<WebApplication> BuildHostAsync(string[] args)
	{
		var parallel = Environment.ProcessorCount > 1;
		var proxies = parallel ? ApplicationServiceProxies.PrepareAsync() : Task.CompletedTask;
		var discovery = parallel ? new ApplicationServiceDiscovery() : null;
		var constructors = Task.CompletedTask;
		try
		{
			var builder = WebApplication.CreateBuilder(args);
			builder.Host.AddAppSettingsSecretsJson()
				.UseAutofac()
				.UseSerilog();
			if (parallel) builder.Host.ConfigureContainer<ContainerBuilder>(ControllerModelDiscovery.Register);
			discovery?.Install(builder.Services);
			await builder.AddApplicationAsync<ShikshaMitraHttpApiHostModule>();
			ApiMvcTiming.Configure(builder);
			if (parallel) constructors = ServiceConstructorWarmup.StartAsync(builder.Services);
			using var interceptors = new ServiceInterceptorCache(builder.Services.GetRegistrationActionList());
			return builder.Build();
		}
		finally
		{
			await Task.WhenAll(proxies, constructors, discovery?.Completion ?? Task.CompletedTask);
		}
	}
}
