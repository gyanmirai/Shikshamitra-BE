using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261216120000_AddSchoolScheduleInboxItems")]
public class AddSchoolScheduleInboxItems : Migration
{
	private const string Table = "NotificationInboxItems";
	private const string OldConstraint = "CK_NotificationInbox_DispatchOrAnnouncement";
	private const string NewConstraint = "CK_NotificationInbox_DispatchOrDirectSource";

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropCheckConstraint(OldConstraint, Table);
		migrationBuilder.AddCheckConstraint(NewConstraint, Table,
			"\"DispatchId\" IS NOT NULL OR \"SourceType\" IN ('Communication.Announcement', 'Academic.SchoolSchedule')");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropCheckConstraint(NewConstraint, Table);
		migrationBuilder.Sql(
			"ALTER TABLE \"NotificationInboxItems\" ADD CONSTRAINT \"CK_NotificationInbox_DispatchOrAnnouncement\" " +
			"CHECK (\"DispatchId\" IS NOT NULL OR \"SourceType\" = 'Communication.Announcement') NOT VALID");
	}
}
