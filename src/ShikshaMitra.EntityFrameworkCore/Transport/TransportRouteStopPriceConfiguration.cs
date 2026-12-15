using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportRouteStopPriceConfiguration : IEntityTypeConfiguration<TransportRouteStopPrice>
{
	public void Configure(EntityTypeBuilder<TransportRouteStopPrice> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportRouteStopPrices", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(price => price.TenantId).IsRequired();
		builder.Property(price => price.Amount).HasPrecision(10, 2);
		builder.HasIndex(price => new { price.TenantId, price.AcademicYearId, price.RouteId, price.StopId, price.EffectiveFrom })
			.IsUnique().HasDatabaseName("IX_TransportRouteStopPrices_ScopeStopDate");
	}
}
