using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportFareRuleConfiguration : IEntityTypeConfiguration<TransportFareRule>
{
	public void Configure(EntityTypeBuilder<TransportFareRule> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportFareRules", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(rule => rule.TargetKey).IsRequired().HasMaxLength(150);
		builder.Property(rule => rule.Amount).HasPrecision(10, 2);
		builder.Property(rule => rule.RatePerKm).HasPrecision(10, 2);
		builder.Property(rule => rule.BandData).IsRequired();
		builder.HasIndex(rule => new { rule.TenantId, rule.AcademicYearId, rule.TargetKey, rule.EffectiveFrom }).IsUnique();
		builder.HasIndex(rule => new { rule.TenantId, rule.AcademicYearId, rule.AcademicMediumId, rule.EffectiveFrom });
		builder.HasIndex(rule => new { rule.TenantId, rule.AcademicYearId, rule.EffectiveFrom });
	}
}

public class TransportFareSessionConfiguration : IEntityTypeConfiguration<TransportFareSession>
{
	public void Configure(EntityTypeBuilder<TransportFareSession> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportFareSessions", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.HasIndex(session => new { session.TenantId, session.AcademicYearId }).IsUnique();
	}
}

public class TransportFareStopDistanceConfiguration : IEntityTypeConfiguration<TransportFareStopDistance>
{
	public void Configure(EntityTypeBuilder<TransportFareStopDistance> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportFareStopDistances", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(distance => distance.DistanceKm).HasPrecision(6, 2);
		builder.HasIndex(distance => new { distance.TenantId, distance.AcademicYearId, distance.RouteId, distance.StopId, distance.Service })
			.IsUnique();
	}
}

public class TransportFareRoutePeriodConfiguration : IEntityTypeConfiguration<TransportFareRoutePeriod>
{
	public void Configure(EntityTypeBuilder<TransportFareRoutePeriod> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportFareRoutePeriods", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.HasIndex(period => new { period.TenantId, period.AcademicYearId, period.AcademicMediumId, period.RouteId }).IsUnique();
	}
}
