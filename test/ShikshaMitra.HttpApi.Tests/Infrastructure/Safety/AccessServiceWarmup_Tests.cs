using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using OpenIddict.Server;
using OpenIddict.Validation;
using ShikshaMitra.Diagnostics;
using ShikshaMitra.HostTenants;
using Volo.Abp.Identity;
using Volo.Abp.PermissionManagement;
using Volo.Abp.SettingManagement;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

public class AccessServiceWarmup_Tests
{
	[Fact]
	public async Task Startup_activates_only_the_selected_services_and_disposes_them_without_calls()
	{
		var tenants = Substitute.For<ITenantLookupRepository, IDisposable>();
		var units = Substitute.For<IOrganizationUnitRepository, IDisposable>();
		var links = Substitute.For<IIdentityLinkUserRepository, IDisposable>();
		var grants = Substitute.For<IPermissionGrantRepository, IDisposable>();
		var settings = Substitute.For<ISettingManagementStore, IDisposable>();
		var server = Substitute.For<IOpenIddictServerDispatcher, IDisposable>();
		var validation = Substitute.For<IOpenIddictValidationDispatcher, IDisposable>();
		var serverOptions = Substitute.For<IOptionsMonitor<OpenIddictServerOptions>>();
		var validationOptions = Substitute.For<IOptionsMonitor<OpenIddictValidationOptions>>();
		await using var root = new ServiceCollection()
			.AddScoped(_ => tenants)
			.AddScoped(_ => units)
			.AddScoped(_ => links)
			.AddScoped(_ => grants)
			.AddScoped(_ => settings)
			.AddScoped(_ => server)
			.AddScoped(_ => validation)
			.AddSingleton(serverOptions)
			.AddSingleton(validationOptions)
			.BuildServiceProvider(validateScopes: true);

		await AccessServiceWarmup.StartAsync(root);

		_ = serverOptions.Received(1).CurrentValue;
		_ = validationOptions.Received(1).CurrentValue;
		foreach (var service in new object[] { tenants, units, links, grants, settings, server, validation })
			Assert.Equal(nameof(IDisposable.Dispose), Assert.Single(service.ReceivedCalls()).GetMethodInfo().Name);
	}

	[Fact]
	public async Task Failed_preparation_releases_the_scope_and_the_next_request_can_resolve_normally()
	{
		var first = Substitute.For<ITenantLookupRepository, IDisposable>();
		var next = Substitute.For<ITenantLookupRepository, IDisposable>();
		var calls = 0;
		await using var root = new ServiceCollection()
			.AddScoped(_ => ++calls == 1 ? first : next)
			.AddScoped<IOrganizationUnitRepository>(_ => throw new InvalidOperationException())
			.BuildServiceProvider(validateScopes: true);

		await AccessServiceWarmup.StartAsync(root);

		Assert.Equal(nameof(IDisposable.Dispose), first.ReceivedCalls().Single().GetMethodInfo().Name);
		await using var request = root.CreateAsyncScope();
		Assert.Same(next, request.ServiceProvider.GetRequiredService<ITenantLookupRepository>());
	}
}
