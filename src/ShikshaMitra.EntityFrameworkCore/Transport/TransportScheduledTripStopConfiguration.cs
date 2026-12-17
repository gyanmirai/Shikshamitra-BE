using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportScheduledTripStopConfiguration : IEntityTypeConfiguration<TransportScheduledTripStop>
{
	public void Configure(EntityTypeBuilder<TransportScheduledTripStop> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportScheduledTripStops", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.HasOne<TransportScheduledTrip>().WithMany().HasForeignKey(stop => stop.ScheduledTripId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<TransportStop>().WithMany().HasForeignKey(stop => stop.StopId).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(stop => new { stop.ScheduledTripId, stop.StopId }).IsUnique().HasFilter("\"IsDeleted\" = FALSE");
		builder.HasIndex(stop => new { stop.ScheduledTripId, stop.Order }).IsUnique().HasFilter("\"IsDeleted\" = FALSE");
	}
}
