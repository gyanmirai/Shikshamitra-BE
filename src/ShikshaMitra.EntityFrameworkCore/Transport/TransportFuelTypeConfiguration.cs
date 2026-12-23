using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportFuelTypeConfiguration : IEntityTypeConfiguration<TransportFuelType>
{
	public void Configure(EntityTypeBuilder<TransportFuelType> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportFuelTypes", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.HasIndex(row => new { row.TenantId, row.AcademicYearId }).HasDatabaseName("IX_TransportFuelType_TenantYear");

		builder.Property(x => x.AcademicMediumId).IsRequired();
		builder.Property(x => x.Name).IsRequired().HasMaxLength(100);
		builder.Property(x => x.Description).HasMaxLength(500);
		builder.Property(x => x.IsActive).IsRequired();

		builder.HasIndex(x => x.AcademicMediumId);
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId, x.AcademicMediumId, x.Name })
			.HasDatabaseName("IX_TransportFuelType_YearNaturalKey").IsUnique().HasFilter("\"IsDeleted\" = FALSE");
	}
}
