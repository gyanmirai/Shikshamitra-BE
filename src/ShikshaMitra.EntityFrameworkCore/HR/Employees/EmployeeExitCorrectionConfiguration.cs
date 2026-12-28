using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.HR.Employees;

public class EmployeeExitCorrectionConfiguration : IEntityTypeConfiguration<EmployeeExitCorrection>
{
	public void Configure(EntityTypeBuilder<EmployeeExitCorrection> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "EmployeeExitCorrections", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();

		builder.Property(x => x.Reason).HasMaxLength(EmployeeExitCorrection.MaxReasonLength).IsRequired();
		builder.Property(x => x.DecisionRemarks).HasMaxLength(EmployeeExitCorrection.MaxReasonLength);

		builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.CreationTime })
			.HasDatabaseName("IX_EmployeeExitCorrections_Employee");
		builder.HasOne<Employee>()
			.WithMany()
			.HasForeignKey(x => x.EmployeeId)
			.OnDelete(DeleteBehavior.Restrict);
	}
}
