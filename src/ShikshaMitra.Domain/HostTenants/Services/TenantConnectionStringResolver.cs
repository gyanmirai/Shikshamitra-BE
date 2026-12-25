using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HostTenants;

[Dependency(ReplaceServices = true)]
[ExposeServices(typeof(IConnectionStringResolver), typeof(MultiTenantConnectionStringResolver), IncludeSelf = true)]
public class TenantConnectionStringResolver(
	IOptionsMonitor<AbpDbConnectionOptions> options, ICurrentTenant currentTenant,
	IServiceProvider serviceProvider, IServiceScopeFactory scopes, IUnitOfWorkManager units)
	: MultiTenantConnectionStringResolver(options, currentTenant, serviceProvider)
{
	// ABP resolves a connection on each repository access, even within the same transaction.
	// This lookup only selects a route. Middleware and workers still use ITenantStore for access.
	protected override async Task<TenantConfiguration?> FindTenantConfigurationAsync(Guid tenantId)
	{
		if (units.Current is { } unit)
		{
			// Share only the lookup service in the owning scope. Tenant and route can change within a unit.
			var store = unit.GetOrAddItem(typeof(TenantConnectionStringResolver).FullName!,
				_ => unit.ServiceProvider.GetRequiredService<TenantActivityStore>());
			return await store.FindForRoutingAsync(tenantId);
		}

		using var scope = scopes.CreateScope();
		return await scope.ServiceProvider.GetRequiredService<TenantActivityStore>().FindForRoutingAsync(tenantId);
	}
}
