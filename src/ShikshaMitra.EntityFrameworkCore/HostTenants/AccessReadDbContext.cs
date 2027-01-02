using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.TenantManagement.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.HostTenants;

// Resolve the school on the host, then check its account on the resolved school connection.
// Each operation has its own unit of work. Never reuse a context across that boundary.
[ConnectionStringName("Default")]
public partial class AccessReadDbContext(DbContextOptions<AccessReadDbContext> options)
	: AbpDbContext<AccessReadDbContext>(options), ITenantManagementDbContext
{
	public DbSet<Tenant> Tenants => Set<Tenant>();
	public DbSet<TenantConnectionString> TenantConnectionStrings => Set<TenantConnectionString>();

	protected override void OnModelCreating(ModelBuilder builder)
	{
		base.OnModelCreating(builder);
		builder.ConfigureTenantManagement();
		ConfigureMembership(builder);
		builder.Entity<AccountState>(b =>
		{
			b.HasNoKey();
			b.ToView(AbpIdentityDbProperties.DbTablePrefix + "Users", AbpIdentityDbProperties.DbSchema);
		});
	}

	public Task<bool> IsDisabledAsync(Guid userId, Guid? schoolId, CancellationToken token) =>
		Set<AccountState>().AnyAsync(x => x.Id == userId && x.TenantId == schoolId && (x.IsDeleted || !x.IsActive), token);

	// Deleted accounts must stay visible to this check.
	private sealed class AccountState : IMultiTenant
	{
		public Guid Id { get; set; }
		public Guid? TenantId { get; set; }
		public bool IsDeleted { get; set; }
		public bool IsActive { get; set; }
		public bool TwoFactorEnabled { get; set; }
		public string SecurityStamp { get; set; } = null!;
	}

	// ABP completes even read-only units of work with a save. Only an empty save is valid.
	public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
		ChangeTracker.HasChanges() ? throw new NotSupportedException("School access queries are read-only.") : 0;

	public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return Task.FromResult(SaveChanges(acceptAllChangesOnSuccess));
	}
}
