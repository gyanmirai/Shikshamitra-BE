using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261227010000_AddFamilySuggestionFeedback")]
public class AddFamilySuggestionFeedback : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<string>("Feedback", "FamilySuggestions",
			type: "character varying(4000)", maxLength: 4000, nullable: true);
		migrationBuilder.DropCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems");
		migrationBuilder.AddCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems",
			"\"DispatchId\" IS NOT NULL OR \"SourceType\" IN ('Communication.Announcement', 'Academic.SchoolSchedule', 'Communication.Appointment', 'Communication.SuggestionFeedback')");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("DELETE FROM \"NotificationInboxItems\" WHERE \"SourceType\" = 'Communication.SuggestionFeedback'");
		migrationBuilder.DropCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems");
		migrationBuilder.AddCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems",
			"\"DispatchId\" IS NOT NULL OR \"SourceType\" IN ('Communication.Announcement', 'Academic.SchoolSchedule', 'Communication.Appointment')");
		migrationBuilder.DropColumn("Feedback", "FamilySuggestions");
	}
}
