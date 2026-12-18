using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportLegacyTripLinkConfiguration : IEntityTypeConfiguration<TransportLegacyTripLink>
{
	public void Configure(EntityTypeBuilder<TransportLegacyTripLink> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportLegacyTripLinks", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.HasIndex(row => new { row.TenantId, row.AcademicYearId }).HasDatabaseName("IX_TransportLegacyTripLink_TenantYear");
		builder.Property(x => x.TenantId).IsRequired();
		builder.Property(x => x.Direction).HasMaxLength(6).IsRequired();
		builder.HasIndex(x => new { x.TenantId, x.AcademicMediumId, x.AssignmentId, x.Direction }).IsUnique();
		builder.HasIndex(x => x.ScheduledTripId);
		builder.HasOne<TransportScheduledTrip>().WithMany()
			.HasForeignKey(x => x.ScheduledTripId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<TransportMemberRouteAssignment>().WithMany()
			.HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Restrict);
	}
}
