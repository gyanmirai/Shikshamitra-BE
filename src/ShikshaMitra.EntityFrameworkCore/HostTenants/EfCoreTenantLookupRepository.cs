using System;
using System.Threading.Tasks;
using ShikshaMitra.HostTenants;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.TenantManagement;
using Volo.Abp.TenantManagement.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.HostTenants;

// Reuse ABP's lookups, including connection strings, without replacing the write repository.
[ExposeServices(typeof(ITenantLookupRepository))]
public class EfCoreTenantLookupRepository(IDbContextProvider<AccessReadDbContext> contexts)
	: EfCoreTenantRepository(new Provider(contexts)), ITenantLookupRepository
{
	private sealed class Provider(IDbContextProvider<AccessReadDbContext> contexts)
		: IDbContextProvider<ITenantManagementDbContext>
	{
		[Obsolete("Use GetDbContextAsync instead.")]
		public ITenantManagementDbContext GetDbContext() => contexts.GetDbContext();

		public async Task<ITenantManagementDbContext> GetDbContextAsync() => await contexts.GetDbContextAsync();
	}
}
