using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportAttendanceRunConfiguration : IEntityTypeConfiguration<TransportAttendanceRun>
{
	public void Configure(EntityTypeBuilder<TransportAttendanceRun> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportAttendanceRuns", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(run => run.RouteName).HasMaxLength(256).IsRequired();
		builder.Property(run => run.TripName).HasMaxLength(100).IsRequired();
		builder.Property(run => run.Direction).HasMaxLength(6).IsRequired();
		builder.Property(run => run.Vehicle).HasMaxLength(64);
		builder.Property(run => run.StopsJson).HasColumnType("jsonb").IsRequired();
		builder.Property(run => run.RidersJson).HasColumnType("jsonb").IsRequired();
		builder.Property(run => run.EventsJson).HasColumnType("jsonb").IsRequired();
		builder.HasIndex(run => new { run.TenantId, run.ScheduledTripId, run.ServiceDate }).IsUnique();
		builder.HasIndex(run => new { run.TenantId, run.AcademicMediumId, run.AcademicYearId, run.ServiceDate });
		builder.HasOne<TransportScheduledTrip>().WithMany().HasForeignKey(run => run.ScheduledTripId).OnDelete(DeleteBehavior.Restrict);
	}
}
