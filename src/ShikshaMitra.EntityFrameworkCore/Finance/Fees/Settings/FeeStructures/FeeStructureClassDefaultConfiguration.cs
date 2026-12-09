using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Finance.Fees.Settings.FeeStructures;

public class FeeStructureClassDefaultConfiguration : IEntityTypeConfiguration<FeeStructureClassDefault>
{
	public void Configure(EntityTypeBuilder<FeeStructureClassDefault> builder)
	{
		builder.ToTable("Finance_FeeStructureClassDefaults", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.HasOne<Standard>().WithOne().HasForeignKey<FeeStructureClassDefault>(x => x.Id)
			.OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<FeeStructure>().WithMany().HasForeignKey(x => x.FeeStructureId)
			.OnDelete(DeleteBehavior.Restrict)
			.HasConstraintName("FK_FeeStructureClassDefault_FeeStructure");
	}
}
