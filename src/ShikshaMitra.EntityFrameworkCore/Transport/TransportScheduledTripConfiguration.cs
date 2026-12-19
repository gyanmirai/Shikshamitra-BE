using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportScheduledTripConfiguration : IEntityTypeConfiguration<TransportScheduledTrip>
{
	public void Configure(EntityTypeBuilder<TransportScheduledTrip> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportScheduledTrips", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.HasIndex(row => new { row.TenantId, row.AcademicYearId }).HasDatabaseName("IX_TransportScheduledTrip_TenantYear");
		builder.Property(trip => trip.Name).HasMaxLength(100).IsRequired();
		builder.Property(trip => trip.Direction).HasMaxLength(6).IsRequired();
		builder.Property(trip => trip.LegacyDirection).HasMaxLength(6);
		builder.HasOne<TransportRoute>().WithMany().HasForeignKey(trip => trip.RouteId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<TransportVehicle>().WithMany().HasForeignKey(trip => trip.VehicleId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<TransportStaff>().WithMany().HasForeignKey(trip => trip.DriverStaffId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<TransportStaff>().WithMany().HasForeignKey(trip => trip.AttendantStaffId).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(trip => new { trip.TenantId, trip.AcademicMediumId, trip.RouteId, trip.LegacyDirection }).IsUnique();
	}
}
