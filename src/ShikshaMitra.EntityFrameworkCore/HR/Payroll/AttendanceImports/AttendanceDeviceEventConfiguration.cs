using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

public class AttendanceDeviceEventConfiguration : IEntityTypeConfiguration<AttendanceDeviceEvent>
{
	public void Configure(EntityTypeBuilder<AttendanceDeviceEvent> builder)
	{
		builder.ToTable("HR_AttendanceDeviceEvents");
		builder.ConfigureByConvention();
		builder.Property(x => x.TenantId).IsRequired();
		builder.Property(x => x.IntegrationProvider).HasMaxLength(100).IsRequired();
		builder.Property(x => x.ExternalEventId).HasMaxLength(100).IsRequired();
		builder.Property(x => x.SchoolTimeZone).HasMaxLength(128).IsRequired();
		builder.Property(x => x.Direction).HasMaxLength(3).IsRequired();
		builder.Property(x => x.Status).HasMaxLength(12).IsRequired();
		builder.Property(x => x.ErrorCode).HasMaxLength(128);
		builder.HasIndex(x => new { x.TenantId, x.IntegrationProvider, x.ExternalEventId })
			.IsUnique().HasDatabaseName("IX_HR_DeviceEvents_Reference");
		builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.AttendanceDate })
			.HasDatabaseName("IX_HR_DeviceEvents_StaffDate");
		builder.HasIndex(x => new { x.TenantId, x.Status, x.CreationTime, x.Id })
			.HasDatabaseName("IX_HR_DeviceEvents_Status");
		builder.HasIndex(x => new { x.TenantId, x.CreationTime, x.Id })
			.HasDatabaseName("IX_HR_DeviceEvents_Created");
	}
}
