using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Transport;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Transport;

public class TransportPricingModelConfiguration : IEntityTypeConfiguration<TransportPricingModel>
{
	public void Configure(EntityTypeBuilder<TransportPricingModel> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "TransportPricingModels", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(model => model.TenantId).IsRequired();
		builder.Property(model => model.RateHistory).IsRequired();
		builder.HasIndex(model => new { model.TenantId, model.AcademicYearId }).IsUnique();
	}
}
