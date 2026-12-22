using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportSeatAllocationConfiguration : IEntityTypeConfiguration<TransportSeatAllocation>
{
	public void Configure(EntityTypeBuilder<TransportSeatAllocation> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportSeatAllocations", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(row => row.Direction).IsRequired().HasMaxLength(10);
		builder.HasIndex(row => new { row.TenantId, row.AcademicYearId, row.ScheduledTripId, row.EffectiveFrom });
		builder.HasIndex(row => new { row.VehicleId, row.EffectiveTo });
		builder.HasIndex(row => new { row.AssignmentId, row.Direction, row.EffectiveTo });
		builder.HasIndex(row => new { row.ScheduledTripId, row.Row, row.Position }).IsUnique().HasFilter("\"EffectiveTo\" IS NULL");
		builder.HasOne<TransportMemberRouteAssignment>().WithMany().HasForeignKey(row => row.AssignmentId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<TransportScheduledTrip>().WithMany().HasForeignKey(row => row.ScheduledTripId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<TransportVehicleSeatLayout>().WithMany().HasForeignKey(row => row.LayoutId).OnDelete(DeleteBehavior.Restrict);
	}
}
