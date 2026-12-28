using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261228183000_AllowTransportRequestMessageInboxSource")]
public class AllowTransportRequestMessageInboxSource : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems");
		migrationBuilder.AddCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems",
			"\"DispatchId\" IS NOT NULL OR \"SourceType\" IN ('Communication.Announcement', 'Academic.SchoolSchedule', 'Communication.Appointment', 'Communication.SuggestionFeedback', 'Transport.RequestMessage')");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems");
		migrationBuilder.AddCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems",
			"\"DispatchId\" IS NOT NULL OR \"SourceType\" IN ('Communication.Announcement', 'Academic.SchoolSchedule', 'Communication.Appointment', 'Communication.SuggestionFeedback')");
	}
}
