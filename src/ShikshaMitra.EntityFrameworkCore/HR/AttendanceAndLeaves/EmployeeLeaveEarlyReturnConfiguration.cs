using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class EmployeeLeaveEarlyReturnConfiguration : IEntityTypeConfiguration<EmployeeLeaveEarlyReturn>
{
	public void Configure(EntityTypeBuilder<EmployeeLeaveEarlyReturn> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "EmployeeLeaveEarlyReturns", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();

		builder.Property(x => x.PreviousEndDate).HasColumnType("date");
		builder.Property(x => x.ReturnDate).HasColumnType("date");
		builder.Property(x => x.Reason).HasMaxLength(EmployeeLeaveEarlyReturn.MaxReasonLength).IsRequired();
		builder.Property(x => x.DecisionRemarks).HasMaxLength(EmployeeLeaveEarlyReturn.MaxReasonLength);
		builder.Property(x => x.RestoredUnits).HasPrecision(18, 2);
		builder.Property(x => x.CreditUnits).HasPrecision(18, 2);

		builder.HasIndex(x => new { x.TenantId, x.EmployeeLeaveId, x.CreationTime })
			.HasDatabaseName("IX_EmployeeLeaveEarlyReturns_Leave");
		builder.HasOne<EmployeeLeave>()
			.WithMany()
			.HasForeignKey(x => x.EmployeeLeaveId)
			.OnDelete(DeleteBehavior.Restrict);
	}
}
