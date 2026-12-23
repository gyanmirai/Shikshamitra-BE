using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportSeatLayoutConfiguration : IEntityTypeConfiguration<TransportSeatLayout>
{
	public void Configure(EntityTypeBuilder<TransportSeatLayout> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportSeatLayouts", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(row => row.Name).IsRequired().HasMaxLength(100);
		builder.Property(row => row.NormalizedName).IsRequired().HasMaxLength(100);
		builder.Property(row => row.DefinitionJson).IsRequired();
		builder.HasIndex(row => new { row.TenantId, row.AcademicYearId, row.NormalizedName }).IsUnique();
		builder.HasIndex(row => new { row.TenantId, row.AcademicYearId, row.VehicleTypeId });
		builder.HasOne<TransportVehicleType>().WithMany().HasForeignKey(row => row.VehicleTypeId).OnDelete(DeleteBehavior.Restrict);
	}
}

public class TransportVehicleSeatLayoutConfiguration : IEntityTypeConfiguration<TransportVehicleSeatLayout>
{
	public void Configure(EntityTypeBuilder<TransportVehicleSeatLayout> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportVehicleSeatLayouts", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(row => row.TemplateName).IsRequired().HasMaxLength(100);
		builder.Property(row => row.DefinitionJson).IsRequired();
		builder.HasIndex(row => new { row.VehicleId, row.Version }).IsUnique();
		builder.HasIndex(row => new { row.TenantId, row.AcademicYearId });
		builder.HasOne<TransportVehicle>().WithMany().HasForeignKey(row => row.VehicleId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<TransportSeatLayout>().WithMany().HasForeignKey(row => row.TemplateId).OnDelete(DeleteBehavior.Restrict);
	}
}
