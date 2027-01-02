using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HostTenants;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<TenantStatusChange> TenantStatusChanges => Set<TenantStatusChange>();
	public DbSet<SchoolSupportGrant> SchoolSupportGrants => Set<SchoolSupportGrant>();
	public DbSet<SchoolSupportRead> SchoolSupportReads => Set<SchoolSupportRead>();
	public DbSet<TenantHrAvailabilityChange> TenantHrAvailabilityChanges => Set<TenantHrAvailabilityChange>();
}
