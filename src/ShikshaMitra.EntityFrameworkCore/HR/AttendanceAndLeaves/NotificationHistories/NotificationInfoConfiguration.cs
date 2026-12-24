using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.HR.AttendanceAndLeaves;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;

public class NotificationInfoConfiguration : IEntityTypeConfiguration<NotificationInfo>
{
	public void Configure(EntityTypeBuilder<NotificationInfo> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "NotificationInfos", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(x => x.DeliveryStatus).HasMaxLength(16);
		builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.AttendanceDate, x.NotificationType })
			.IsUnique().HasDatabaseName("IX_HR_AttendanceMail_Once");
		builder.HasIndex(x => new { x.TenantId, x.DueAt, x.Id }).HasFilter("\"DueAt\" IS NOT NULL");
		builder.HasIndex(x => new { x.TenantId, x.NotificationTime, x.Id });
		builder.HasIndex(x => new { x.TenantId, x.DeliveryStatus, x.NotificationTime, x.Id })
			.HasDatabaseName("IX_HR_AttendanceMail_History");
	}
}
