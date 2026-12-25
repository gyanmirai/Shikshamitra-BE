using Microsoft.EntityFrameworkCore;
using ShikshaMitra.TenantSettings.SchoolIdentity;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<SchoolIdentityProfile> SchoolIdentityProfiles => Set<SchoolIdentityProfile>();
	public DbSet<SchoolIdentityAsset> SchoolIdentityAssets => Set<SchoolIdentityAsset>();
	public DbSet<SchoolIdentityRevision> SchoolIdentityRevisions => Set<SchoolIdentityRevision>();
}
