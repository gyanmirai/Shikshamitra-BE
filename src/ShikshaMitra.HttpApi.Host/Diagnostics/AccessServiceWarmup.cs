using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Server;
using OpenIddict.Validation;
using Serilog;
using ShikshaMitra.HostTenants;
using Volo.Abp.Identity;
using Volo.Abp.PermissionManagement;
using Volo.Abp.SettingManagement;

namespace ShikshaMitra.Diagnostics;

public static class AccessServiceWarmup
{
	public static Task StartAsync(IServiceProvider services) => Task.Run(async () =>
	{
		try
		{
			// Autofac creates these interface proxy types on first activation.
			// Do not invoke the services or retain the scope for a request.
			await using var scope = services.CreateAsyncScope();
			var provider = scope.ServiceProvider;
			_ = provider.GetRequiredService<ITenantLookupRepository>();
			_ = provider.GetRequiredService<IOrganizationUnitRepository>();
			_ = provider.GetRequiredService<IIdentityLinkUserRepository>();
			_ = provider.GetRequiredService<IPermissionGrantRepository>();
			_ = provider.GetRequiredService<ISettingManagementStore>();

			// All three school entry requests use the local OpenIddict server and bearer
			// validation stack. Build their option graphs once before the first concurrent
			// calls. The dispatchers remain scoped and never process a token here.
			_ = provider.GetRequiredService<IOptionsMonitor<OpenIddictServerOptions>>().CurrentValue;
			_ = provider.GetRequiredService<IOptionsMonitor<OpenIddictValidationOptions>>().CurrentValue;
			_ = provider.GetRequiredService<IOpenIddictServerDispatcher>();
			_ = provider.GetRequiredService<IOpenIddictValidationDispatcher>();
		}
		catch (Exception exception)
		{
			Log.Warning("Access service warmup failed ({ExceptionType}).", exception.GetType().Name);
		}
	});
}
