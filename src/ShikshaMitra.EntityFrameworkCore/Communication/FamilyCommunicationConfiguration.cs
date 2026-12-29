using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Communication;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Communication;

public sealed class FamilySuggestionConfiguration : IEntityTypeConfiguration<FamilySuggestion>
{
	public void Configure(EntityTypeBuilder<FamilySuggestion> builder)
	{
		builder.ToTable("FamilySuggestions");
		builder.ConfigureByConvention();
		builder.Property(x => x.Scope).HasMaxLength(10).IsRequired();
		builder.Property(x => x.Visibility).HasMaxLength(10).IsRequired();
		builder.Property(x => x.SenderName).HasMaxLength(256).IsRequired();
		builder.Property(x => x.Title).HasMaxLength(200).IsRequired();
		builder.Property(x => x.Description).HasMaxLength(4000).IsRequired();
		builder.Property(x => x.Feedback).HasMaxLength(4000);
		builder.HasIndex(x => new { x.TenantId, x.SenderId, x.CreatedAt });
		builder.HasIndex(x => new { x.TenantId, x.CreatedAt });
	}
}

public sealed class FamilyAppointmentConfiguration : IEntityTypeConfiguration<FamilyAppointment>
{
	public void Configure(EntityTypeBuilder<FamilyAppointment> builder)
	{
		builder.ToTable("FamilyAppointments");
		builder.ConfigureByConvention();
		builder.Property(x => x.Status).HasMaxLength(10).IsRequired();
		builder.Property(x => x.TeacherName).HasMaxLength(256).IsRequired();
		builder.Property(x => x.Reason).HasMaxLength(2000).IsRequired();
		builder.Property(x => x.DeclineReason).HasMaxLength(1000);
		builder.HasIndex(x => new { x.TenantId, x.RequesterId, x.CreatedAt });
		builder.HasIndex(x => new { x.TenantId, x.TeacherId, x.Status, x.StartAt });
	}
}
