using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HostTenants;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.HostTenants;

public class SchoolSupportGrantConfiguration : IEntityTypeConfiguration<SchoolSupportGrant>,
	IEntityTypeConfiguration<SchoolSupportRead>
{
	public void Configure(EntityTypeBuilder<SchoolSupportGrant> builder)
	{
		builder.ToTable("SchoolSupportGrants");
		builder.ConfigureByConvention();
		builder.HasIndex(x => new { x.TargetTenantId, x.CaseId }).IsUnique();
		builder.HasIndex(x => new { x.TargetTenantId, x.ApprovedAtUtc });
		builder.HasIndex(x => new { x.OperatorId, x.ExpiresAtUtc });
		builder.Property(x => x.RevokedAtUtc).IsConcurrencyToken();
	}

	public void Configure(EntityTypeBuilder<SchoolSupportRead> builder)
	{
		builder.ToTable("SchoolSupportReads");
		builder.ConfigureByConvention();
		builder.HasOne<SchoolSupportGrant>().WithMany().HasForeignKey(x => x.GrantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(x => new { x.GrantId, x.AccessedAtUtc });
	}
}
