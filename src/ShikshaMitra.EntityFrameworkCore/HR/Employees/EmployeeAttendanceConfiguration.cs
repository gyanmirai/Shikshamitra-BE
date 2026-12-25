using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.Employees;

public class EmployeeAttendanceConfiguration : IEntityTypeConfiguration<EmployeeAttendance>
{
	public void Configure(EntityTypeBuilder<EmployeeAttendance> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "EmployeeAttendances", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();

		builder.HasKey(e => e.Id);

		builder.Property(e => e.StatusType)
			.IsRequired()
			.HasConversion<string>()
			.HasMaxLength(20);

		builder.Property(e => e.Source)
			.IsRequired()
			.HasConversion<int>();

		builder.Property(e => e.EducationMediumStageId)
			.IsRequired(false);

		builder.Property(e => e.AttendanceDate)
			.IsRequired()
			.HasColumnType("date");

		builder.Property(e => e.TimeIn)
			.IsRequired(false)
			.HasColumnType("timestamptz");

		builder.Property(e => e.TimeOut)
			.IsRequired(false)
			.HasColumnType("timestamptz");

		builder.Property(e => e.SchoolLocalTimeIn).HasColumnType("time without time zone");
		builder.Property(e => e.SchoolLocalTimeOut).HasColumnType("time without time zone");
		builder.Property(e => e.ResolvedPunchInUtc).HasColumnType("timestamptz");
		builder.Property(e => e.ResolvedPunchOutUtc).HasColumnType("timestamptz");
		builder.Property(e => e.AcceptedExpectedWorkStart).HasColumnType("time without time zone");
		builder.Property(e => e.AcceptedExpectedWorkEnd).HasColumnType("time without time zone");
		builder.Property(e => e.PayrollFactsChangedAt).HasColumnType("timestamptz");

		builder.Property(e => e.Remarks)
			.HasMaxLength(512);

		builder.Ignore(e => e.HolidayWorkEnded);
		builder.Property(e => e.HolidayWorkReason)
			.HasMaxLength(256);

		builder.HasIndex(e => new { e.EmployeeId });
		builder.HasIndex(e => e.EducationMediumStageId);

		builder.HasIndex(e => new { e.TenantId, e.EmployeeId, e.AttendanceDate })
			.IsUnique()
			.HasDatabaseName("IX_EmployeeAttendances_Tenant_Employee_Date");

		builder.HasIndex(e => new { e.TenantId, e.AttendanceDate })
			.HasDatabaseName("IX_EmployeeAttendances_Tenant_Date");

		builder.HasIndex(e => new { e.TenantId, e.AttendanceDate, e.EducationMediumStageId, e.StatusType })
			.HasDatabaseName("IX_EmployeeAttendances_Tenant_Date_Stage_Status");

		builder.HasOne(e => e.Employee)
			.WithMany()
			.HasForeignKey(e => e.EmployeeId)
			.IsRequired();


	}
}
