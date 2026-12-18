using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261215123000_AddAnnouncementInboxItems")]
public class AddAnnouncementInboxItems : Migration
{
	private const string Table = "NotificationInboxItems";
	private const string InboxSourceConstraint = "CK_NotificationInbox_DispatchOrAnnouncement";

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AlterColumn<Guid>("DispatchId", Table, type: "uuid", nullable: true,
			oldClrType: typeof(Guid), oldType: "uuid");
		migrationBuilder.AddCheckConstraint(InboxSourceConstraint, Table,
			"\"DispatchId\" IS NOT NULL OR \"SourceType\" = 'Communication.Announcement'");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropCheckConstraint(InboxSourceConstraint, Table);
		migrationBuilder.Sql("ALTER TABLE \"NotificationInboxItems\" ALTER COLUMN \"DispatchId\" SET NOT NULL");
	}
}
