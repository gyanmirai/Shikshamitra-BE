using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261226130000_RetireLegacyStudentRecordRequests")]
public class RetireLegacyStudentRecordRequests : Migration
{
	public const string ClosePendingSql = """
		LOCK TABLE "AppStudentRecordTransitions", "AppStudentRecordRenewalCases", "AppStudentRecordReturnHandoffs" IN SHARE ROW EXCLUSIVE MODE;

		WITH closed AS (
			UPDATE "AppStudentRecordTransitions" AS item
			SET "Status" = 'Cancelled',
				"ExtraProperties" = (COALESCE(NULLIF(item."ExtraProperties", ''), '{}')::jsonb || jsonb_build_object(
					'LegacyRetirement', jsonb_build_object('PreviousStatus', item."Status", 'ClosedAt', CURRENT_TIMESTAMP)))::text,
				"ConcurrencyStamp" = gen_random_uuid()::text,
				"LastModificationTime" = CURRENT_TIMESTAMP, "LastModifierId" = NULL
			WHERE NOT item."IsDeleted" AND item."TenantId" IS NOT NULL
				AND item."Status" IN ('Submitted', 'Approved', 'Scheduled', 'Held', 'Exception', 'AwaitingRenewal', 'AwaitingAdmission')
				AND (item."Outcome" IN ('Promote', 'Repeat', 'Hold', 'Return') OR
					(item."Outcome" = 'Correction' AND EXISTS (
						SELECT 1 FROM "AppStudentRecordTransitions" original
						WHERE original."Id" = item."CorrectionOfId" AND original."TenantId" = item."TenantId"
							AND original."Outcome" IN ('Promote', 'Repeat', 'Hold', 'Return'))))
			RETURNING item."Id", item."TenantId", item."CurrentApprovalStage"
		)
		INSERT INTO "AppStudentRecordTransitionEvents" ("Id", "TenantId", "TransitionId", "ActorId", "Action", "Stage", "Remarks", "CreationTime", "CreatorId")
		SELECT gen_random_uuid(), "TenantId", "Id", '00000000-0000-0000-0000-000000000000'::uuid,
			'FeatureRetired', "CurrentApprovalStage", 'Pending legacy request closed by feature retirement. Existing enrollment and owner history retained.', CURRENT_TIMESTAMP, NULL
		FROM closed;

		WITH closed AS (
			UPDATE "AppStudentRecordRenewalCases" AS item
			SET "Status" = 'Cancelled',
				"ExtraProperties" = (COALESCE(NULLIF(item."ExtraProperties", ''), '{}')::jsonb || jsonb_build_object(
					'LegacyRetirement', jsonb_build_object('PreviousStatus', item."Status", 'ClosedAt', CURRENT_TIMESTAMP)))::text,
				"ConcurrencyStamp" = gen_random_uuid()::text,
				"LastModificationTime" = CURRENT_TIMESTAMP, "LastModifierId" = NULL
			WHERE NOT item."IsDeleted" AND item."TenantId" IS NOT NULL AND item."Status" IN ('PendingChecklist', 'Provisioning')
			RETURNING item."TransitionId", item."TenantId"
		)
		INSERT INTO "AppStudentRecordTransitionEvents" ("Id", "TenantId", "TransitionId", "ActorId", "Action", "Stage", "Remarks", "CreationTime", "CreatorId")
		SELECT gen_random_uuid(), closed."TenantId", original."Id", '00000000-0000-0000-0000-000000000000'::uuid,
			'RenewalRetired', original."CurrentApprovalStage", 'Legacy renewal closed; actual enrollment and financial records retained.', CURRENT_TIMESTAMP, NULL
		FROM closed JOIN "AppStudentRecordTransitions" original ON original."Id" = closed."TransitionId" AND original."TenantId" = closed."TenantId";
		""";

	protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(ClosePendingSql);

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		// Retirement is an audited business decision. A schema downgrade must not reopen requests.
	}
}
