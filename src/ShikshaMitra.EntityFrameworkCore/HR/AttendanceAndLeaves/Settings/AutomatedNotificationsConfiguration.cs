using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public class AutomatedNotificationsConfiguration : IEntityTypeConfiguration<AutomatedNotificationsSettings>
{
	public void Configure(EntityTypeBuilder<AutomatedNotificationsSettings> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "AutomatedNotificationsSettings",
			ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.HasIndex(x => new { x.TenantId, x.EmployeeAttendanceStatusType }).IsUnique()
			.HasDatabaseName("IX_HR_AttendanceMail_Status");
	}
}
