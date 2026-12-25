using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HostTenants;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<TenantStatusChange> TenantStatusChanges => Set<TenantStatusChange>();
	public DbSet<TenantHrAvailabilityChange> TenantHrAvailabilityChanges => Set<TenantHrAvailabilityChange>();
}
