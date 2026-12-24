using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HostTenants;

[Dependency(ReplaceServices = true)]
[ExposeServices(typeof(IConnectionStringResolver), typeof(MultiTenantConnectionStringResolver), IncludeSelf = true)]
public class TenantConnectionStringResolver(
	IOptionsMonitor<AbpDbConnectionOptions> options, ICurrentTenant currentTenant,
	IServiceProvider serviceProvider, IServiceScopeFactory scopes)
	: MultiTenantConnectionStringResolver(options, currentTenant, serviceProvider)
{
	// ABP resolves a connection on each repository access, even within the same transaction.
	// This lookup only selects a route. Middleware and workers still use ITenantStore for access.
	protected override async Task<TenantConfiguration?> FindTenantConfigurationAsync(Guid tenantId)
	{
		using var scope = scopes.CreateScope();
		return await scope.ServiceProvider.GetRequiredService<TenantActivityStore>().FindForRoutingAsync(tenantId);
	}
}
