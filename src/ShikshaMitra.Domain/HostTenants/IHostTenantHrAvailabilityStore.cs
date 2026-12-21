using System;
using System.Threading.Tasks;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra.HostTenants;

public interface IHostTenantHrAvailabilityStore
{
	Task EnsureSharedDatabaseAsync();
	Task<Tenant?> FindAsync(Guid schoolId, bool forUpdate = false);
	Task AddChangeAsync(TenantHrAvailabilityChange change);
}
