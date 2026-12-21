using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HostTenants;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.HostTenants;

public class TenantHrAvailabilityChangeConfiguration : IEntityTypeConfiguration<TenantHrAvailabilityChange>
{
	public void Configure(EntityTypeBuilder<TenantHrAvailabilityChange> builder)
	{
		builder.ToTable("TenantHrAvailabilityChanges");
		builder.ConfigureByConvention();
		builder.Property(x => x.CreatorId).IsRequired();
		builder.Property(x => x.Reason).IsRequired().HasMaxLength(HostTenantConsts.MaxReasonLength);
		builder.HasIndex(x => new { x.TargetTenantId, x.CreationTime });
	}
}
