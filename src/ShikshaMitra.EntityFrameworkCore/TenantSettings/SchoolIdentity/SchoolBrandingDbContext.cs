using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.TenantSettings.SchoolIdentity;

[ConnectionStringName("Default")]
public class SchoolBrandingDbContext(DbContextOptions<SchoolBrandingDbContext> options)
	: AbpDbContext<SchoolBrandingDbContext>(options)
{
	protected override void OnModelCreating(ModelBuilder builder)
	{
		builder.Entity<SchoolIdentityProfile>();
		builder.Entity<SchoolIdentityAsset>();
		base.OnModelCreating(builder);
		builder.ApplyConfiguration(new SchoolIdentityProfileConfiguration());
		builder.ApplyConfiguration(new SchoolIdentityAssetConfiguration());
		ScopedModelFilters.Verify(builder);
	}

	// ABP completes even a read-only unit of work with an empty save.
	public override int SaveChanges(bool acceptAllChangesOnSuccess)
	{
		if (!ChangeTracker.AutoDetectChangesEnabled) ChangeTracker.DetectChanges();
		if (ChangeTracker.HasChanges()) throw new NotSupportedException("School branding is read-only.");
		return 0;
	}

	public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return Task.FromResult(SaveChanges(acceptAllChangesOnSuccess));
	}
}
