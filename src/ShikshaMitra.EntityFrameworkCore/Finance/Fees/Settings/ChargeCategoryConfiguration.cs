using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.Finance.Fees.Settings;

public class ChargeCategoryConfiguration : IEntityTypeConfiguration<ChargeCategory>
{
	public void Configure(EntityTypeBuilder<ChargeCategory> builder)
	{
		builder.ToTable("Finance_ChargeCategories", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.HasIndex(x => new { x.RevisionFamilyId, x.VersionNumber })
			.IsUnique()
			.HasDatabaseName("IX_Finance_ChargeCategories_FamilyVersion");
		builder.HasIndex(x => x.RevisionFamilyId)
			.IsUnique()
			.HasFilter("\"SupersededAt\" IS NULL AND \"IsDeleted\" = false")
			.HasDatabaseName("IX_Finance_ChargeCategories_CurrentFamily");
	}
}
