using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.Employees;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class EmployeeFinalSettlementConfiguration : IEntityTypeConfiguration<EmployeeFinalSettlement>
{
	public void Configure(EntityTypeBuilder<EmployeeFinalSettlement> builder)
	{
		builder.ToTable("HR_EmployeeFinalSettlements");
		builder.ConfigureByConvention();

		builder.Property(x => x.PayMonth).IsRequired().HasMaxLength(7);
		builder.Property(x => x.LinesJson).IsRequired();
		builder.Property(x => x.MonthlyGross).HasPrecision(18, 2);
		builder.Property(x => x.BasisDays).HasPrecision(9, 2);
		builder.Property(x => x.LeaveDays).HasPrecision(9, 2);
		builder.Property(x => x.LeaveAmount).HasPrecision(18, 2);
		builder.Property(x => x.NoticeDays).HasPrecision(9, 2);
		builder.Property(x => x.NoticeAmount).HasPrecision(18, 2);

		// One payroll month pays at most one settlement for a person.
		builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.PayMonth }).IsUnique()
			.HasFilter("\"IsDeleted\" = false AND \"IsWithdrawn\" = false")
			.HasDatabaseName("IX_HR_EmployeeFinalSettlements_Employee_Month");
		builder.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
	}
}
