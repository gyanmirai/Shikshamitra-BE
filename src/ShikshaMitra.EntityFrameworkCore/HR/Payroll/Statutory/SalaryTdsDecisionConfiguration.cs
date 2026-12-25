using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.HR.Payroll.Statutory;

public class SalaryTdsDecisionConfiguration : IEntityTypeConfiguration<SalaryTdsDecision>
{
	public void Configure(EntityTypeBuilder<SalaryTdsDecision> builder)
	{
		builder.ToTable("HR_SalaryTdsDecisions");
		builder.ConfigureByConvention();
		builder.Property(x => x.RecordedMonth).HasMaxLength(7).IsRequired();
		builder.Property(x => x.EstimatedSalary).HasPrecision(18, 2);
		builder.Property(x => x.Reason).HasMaxLength(SalaryTdsDecision.MaxReasonLength).IsRequired();
		builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.TaxYear }).IsUnique()
			.HasFilter("\"IsDeleted\" = false").AreNullsDistinct(false);
	}
}
