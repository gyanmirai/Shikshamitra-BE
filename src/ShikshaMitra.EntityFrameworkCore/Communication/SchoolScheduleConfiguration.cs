using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Communication;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Communication;

public sealed class SchoolScheduleConfiguration : IEntityTypeConfiguration<SchoolSchedule>
{
	public void Configure(EntityTypeBuilder<SchoolSchedule> builder)
	{
		builder.ToTable("SchoolSchedules");
		builder.ConfigureByConvention();
		builder.Property(item => item.Version).HasMaxLength(32).IsConcurrencyToken().IsRequired();
		builder.Property(item => item.Details).HasColumnType("jsonb").IsRequired();
		builder.Property(item => item.InviteeUserIds).IsRequired();
		builder.Property(item => item.CoOrganizerIds).IsRequired();
		builder.HasIndex(item => new { item.TenantId, item.AcademicYearId, item.CreatedAt });
	}
}
