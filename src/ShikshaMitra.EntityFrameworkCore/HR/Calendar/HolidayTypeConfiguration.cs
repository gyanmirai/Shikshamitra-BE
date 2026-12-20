using ShikshaMitra.HR.Calendar.HolidayTypes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.EntityFrameworkCore.Communication;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore;

public class HolidayTypeConfiguration : IEntityTypeConfiguration<HolidayType>
{
    public void Configure(EntityTypeBuilder<HolidayType> builder)
    {
        builder.ConfigureLifecycle("HolidayType");
        builder.ToTable("AppHolidayTypes");

        builder.ConfigureByConvention();

        builder.Property(x => x.Name)
            .IsRequired()
            .HasMaxLength(256);

        builder.Property(x => x.Color)
            .IsRequired()
            .HasMaxLength(7);

        builder.Property(x => x.Description)
            .HasMaxLength(500);

        builder.HasIndex(x => new { x.Name, x.TenantId })
            .IsUnique();

        builder.HasIndex(x => x.TenantId);
    }
}
