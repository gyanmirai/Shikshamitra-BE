using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261224140000_IndexAdmissionInquiryEmailDueTime")]
public class IndexAdmissionInquiryEmailDueTime : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<DateTime>(name: "NextEmailDueAt", table: "AppAdmissionInquiries",
			type: "timestamp with time zone", nullable: true);

		// Existing durable intents live in ExtraProperties. Keep their timestamps and terminal states.
		migrationBuilder.Sql("""
			WITH intents AS (
				SELECT "Id", CAST("ExtraProperties" AS jsonb) AS props FROM "AppAdmissionInquiries"
			), schedule AS (
				SELECT "Id", LEAST(
					CASE WHEN props->>'QualificationEmailRequestedAt' IS NOT NULL
						AND COALESCE(props->>'QualificationEmailStatus', '') NOT IN ('Sent', 'Queued', 'Skipped', 'Failed', 'NeedsReview')
					THEN COALESCE((props->>'QualificationEmailNextAttemptAt')::timestamptz,
						(props->>'QualificationEmailRequestedAt')::timestamptz) END,
					CASE WHEN props->>'AcknowledgementEmailRequestedAt' IS NOT NULL
						AND props->>'AcknowledgementEmailStatus' IN ('Pending', 'PendingApproval', 'Processing')
					THEN COALESCE((props->>'AcknowledgementEmailNextAttemptAt')::timestamptz,
						(props->>'AcknowledgementEmailRequestedAt')::timestamptz) END
				) AS due_at FROM intents
			)
			UPDATE "AppAdmissionInquiries" AS inquiry SET "NextEmailDueAt" = schedule.due_at
			FROM schedule WHERE inquiry."Id" = schedule."Id" AND schedule.due_at IS NOT NULL;
			""");

		migrationBuilder.CreateIndex(name: "IX_AdmissionInquiries_NextEmailDueAt", table: "AppAdmissionInquiries",
			columns: ["NextEmailDueAt", "Id"],
			filter: "\"IsDeleted\" = false AND \"TenantId\" IS NOT NULL AND \"NextEmailDueAt\" IS NOT NULL");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex(name: "IX_AdmissionInquiries_NextEmailDueAt", table: "AppAdmissionInquiries");
		migrationBuilder.DropColumn(name: "NextEmailDueAt", table: "AppAdmissionInquiries");
	}
}
