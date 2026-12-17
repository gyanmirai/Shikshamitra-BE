using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.ProfessionalManagement;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.HR.ProfessionalManagement;

public class AppraisalRubricConfiguration : IEntityTypeConfiguration<AppraisalRubric>
{
	public void Configure(EntityTypeBuilder<AppraisalRubric> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "AppraisalRubrics", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(x => x.TenantId).IsRequired();
		builder.Property(x => x.Name).HasMaxLength(120);
		builder.HasIndex(x => new { x.TenantId, x.NameKey }).IsUnique().HasFilter("\"IsDeleted\" = false");
	}
}
