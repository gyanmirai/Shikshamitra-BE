using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.ProfessionalManagement;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.HR.ProfessionalManagement;

public class AppraisalConfiguration : IEntityTypeConfiguration<AppraisalCycle>, IEntityTypeConfiguration<StaffAppraisal>
{
	public void Configure(EntityTypeBuilder<AppraisalCycle> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "AppraisalCycles", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(x => x.TenantId).IsRequired();
		builder.Property(x => x.Name).HasMaxLength(160);
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId, x.Name }).IsUnique();
	}

	public void Configure(EntityTypeBuilder<StaffAppraisal> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "StaffAppraisals", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(x => x.TenantId).IsRequired();
		builder.Property(x => x.ApprovalLevels).HasDefaultValue(1);
		builder.Property(x => x.WorkflowJson).HasDefaultValue("{}");
		builder.Property(x => x.Revision).IsConcurrencyToken();
		builder.Property(x => x.WeightedScore).HasPrecision(3, 2);
		builder.HasOne<AppraisalCycle>().WithMany().HasForeignKey(x => new { x.TenantId, x.CycleId })
			.HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
		builder.HasIndex(x => new { x.TenantId, x.CycleId, x.EmployeeId }).IsUnique();
		builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.Status });
		builder.HasIndex(x => new { x.TenantId, x.ReviewerId, x.Status });
	}
}
