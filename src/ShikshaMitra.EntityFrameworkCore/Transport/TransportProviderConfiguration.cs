using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportProviderConfiguration : IEntityTypeConfiguration<TransportProvider>
{
	public void Configure(EntityTypeBuilder<TransportProvider> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportProviders", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(x => x.AcademicMediumId).IsRequired();
		builder.Property(x => x.Name).IsRequired().HasMaxLength(TransportProvider.MaxNameLength);
		builder.Property(x => x.NormalizedName).IsRequired().HasMaxLength(TransportProvider.MaxNameLength);
		builder.HasIndex(x => new { x.TenantId, x.AcademicMediumId, x.NormalizedName })
			.IsUnique().AreNullsDistinct(false);
	}
}
