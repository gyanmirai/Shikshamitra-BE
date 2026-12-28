using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.Policies;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.HR.Policies;

public sealed class HrPolicyGroupChangeConfiguration : IEntityTypeConfiguration<HrPolicyGroupChange>
{
	public void Configure(EntityTypeBuilder<HrPolicyGroupChange> builder)
	{
		builder.ToTable("HR_PolicyGroupChanges");
		builder.ConfigureByConvention();
		builder.Property(x => x.TenantId).IsRequired();
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId, x.EmployeeId, x.EffectiveFrom, x.GroupId })
			.IsUnique().HasDatabaseName("IX_HR_PolicyGroupChanges_Staff");
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId, x.GroupId, x.EffectiveFrom })
			.HasDatabaseName("IX_HR_PolicyGroupChanges_Group");
	}
}
