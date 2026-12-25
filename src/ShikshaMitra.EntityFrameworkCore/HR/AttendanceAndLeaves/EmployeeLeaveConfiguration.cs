using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Volo.Abp.EntityFrameworkCore.Modeling;
using Volo.Abp.Identity;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class EmployeeLeaveConfiguration : IEntityTypeConfiguration<EmployeeLeave>
{
	public void Configure(EntityTypeBuilder<EmployeeLeave> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "EmployeeLeaves", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();

		builder.Property(e => e.PublicId)
			.UseIdentityAlwaysColumn()
			.ValueGeneratedOnAdd();

		builder.Property(e => e.ApprovedLeaveUnits)
			.HasPrecision(18, 2)
			.HasDefaultValue(0m);
		builder.Property(e => e.PendingCreditUnits).HasPrecision(18, 2).HasDefaultValue(0m);
		builder.Property(e => e.CreditedLeaveUnits).HasPrecision(18, 2).HasDefaultValue(0m);
		builder.Property(e => e.ApprovalRemarks).HasMaxLength(2000);

		builder.HasIndex(e => new { e.TenantId, e.PublicId })
			.IsUnique()
			.HasDatabaseName("IX_EmployeeLeaves_Tenant_PublicId");

		builder.HasIndex(e => new { e.TenantId, e.EmployeeId, e.Status, e.StartDate, e.EndDate })
			.HasDatabaseName("IX_EmployeeLeaves_Overlap");

		builder.Property(e => e.StartDateOnly)
			.HasColumnType("date");

		builder.Property(e => e.EndDateOnly)
			.HasColumnType("date");

		builder.Property(e => e.ApprovedLeaveStart).HasColumnType("time without time zone");
		builder.Property(e => e.ApprovedLeaveEnd).HasColumnType("time without time zone");
		builder.Property(e => e.ApprovedExpectedWorkStart).HasColumnType("time without time zone");
		builder.Property(e => e.ApprovedExpectedWorkEnd).HasColumnType("time without time zone");

		builder.HasIndex(e => new { e.TenantId, e.Status, e.StartDateOnly, e.EndDateOnly, e.EmployeeId })
			.HasDatabaseName("IX_EmployeeLeaves_Dashboard_DateScope");

		builder.HasOne(e => e.Employee)
			.WithMany()
			.HasForeignKey(e => e.EmployeeId)
			.OnDelete(DeleteBehavior.Restrict);

		builder.Navigation(e => e.Employee).AutoInclude();

		builder.HasOne(e => e.LeavePolicy)
			.WithMany()
			.HasForeignKey(e => e.LeavePolicyId)
			.OnDelete(DeleteBehavior.Restrict);

		builder.HasOne(e => e.LeavePolicyRule)
			.WithMany()
			.HasForeignKey(e => e.LeavePolicyRuleId)
			.OnDelete(DeleteBehavior.Restrict);

		builder.Property(e => e.PaidType)
			.IsRequired();

		builder.HasIndex(e => new { e.EmployeeId, e.LeavePolicyRuleId, e.Status })
			.HasDatabaseName("IX_EmployeeLeaves_Rule_Balance");

		builder.HasIndex(e => new { e.EmployeeId, e.LeavePolicyId, e.PaidType, e.Status })
			.HasDatabaseName("IX_EmployeeLeaves_PaidType_Balance");

		builder.Navigation(e => e.LeavePolicy).AutoInclude();
		builder.Navigation(e => e.LeavePolicyRule).AutoInclude();
	}
}
