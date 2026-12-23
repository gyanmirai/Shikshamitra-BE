using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportVehicleTypeConfiguration : IEntityTypeConfiguration<TransportVehicleType>
{
	public void Configure(EntityTypeBuilder<TransportVehicleType> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportVehicleTypes", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.HasIndex(row => new { row.TenantId, row.AcademicYearId }).HasDatabaseName("IX_TransportVehicleType_TenantYear");

		builder.Property(x => x.AcademicMediumId).IsRequired();
		builder.Property(x => x.Name).IsRequired().HasMaxLength(100);
		builder.Property(x => x.ApproxSittingRange).HasMaxLength(50);
		builder.Property(x => x.Description).HasMaxLength(500);
		builder.Property(x => x.IsActive).IsRequired();

		builder.HasIndex(x => x.AcademicMediumId);
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId, x.AcademicMediumId, x.Name })
			.HasDatabaseName("IX_TransportVehicleType_YearNaturalKey").IsUnique().HasFilter("\"IsDeleted\" = FALSE");
	}
}
