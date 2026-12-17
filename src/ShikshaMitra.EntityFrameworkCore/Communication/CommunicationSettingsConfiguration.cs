using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Communication.Settings;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Communication;

internal static class CommunicationSettingConfiguration
{
    internal static void ConfigureLifecycle<T>(this EntityTypeBuilder<T> builder,
        string indexPrefix, string scope = "", params string[] defaultPartitions) where T : class, ICommunicationSetting
    {
        builder.Property(x => x.NormalizedName).HasMaxLength(300).IsRequired();
        var rows = "\"IsDeleted\" = FALSE" + scope;
        builder.HasIndex("TenantId", nameof(ICommunicationSetting.NormalizedName))
            .IsUnique().HasFilter(rows).HasDatabaseName($"UX_{indexPrefix}_Name");
        builder.HasIndex(["TenantId", .. defaultPartitions, nameof(ICommunicationSetting.IsDefault)])
            .IsUnique().HasFilter(rows + " AND \"IsActive\" = TRUE AND \"IsDefault\" = TRUE")
            .HasDatabaseName($"UX_{indexPrefix}_Default");
    }
}

public class CommunicationPriorityConfiguration : IEntityTypeConfiguration<CommunicationPriority>
{
    public void Configure(EntityTypeBuilder<CommunicationPriority> builder)
    {
        builder.ToTable("CommunicationPriorities");
        builder.ConfigureByConvention();
        builder.Property(x => x.Name).HasMaxLength(80).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.Property(x => x.BadgeColor).HasMaxLength(10);
        builder.HasIndex(x => new { x.TenantId, x.LegacyLevel }).IsUnique()
            .HasFilter("\"IsDeleted\" = FALSE AND \"LegacyLevel\" IS NOT NULL");
        builder.ConfigureLifecycle("CommunicationPriority");
    }
}
