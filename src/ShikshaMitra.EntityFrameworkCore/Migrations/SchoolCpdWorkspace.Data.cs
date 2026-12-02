using Microsoft.EntityFrameworkCore.Migrations;

namespace ShikshaMitra.Migrations;

public partial class SchoolCpdWorkspace
{
	private static void BackfillLegacyCpdEmployeeIdentity(MigrationBuilder migrationBuilder) =>
		migrationBuilder.Sql(
			"""
			UPDATE "AppTeacherCpdClaims" claim
			SET "EmployeeId" = member."TeacherEmployeeId"
			FROM "AppTeacherPilotMembers" member
			WHERE claim."TenantId" = member."TenantId" AND claim."MemberId" = member."Id";

			CREATE FUNCTION school_cpd_preserve_member_identity() RETURNS trigger LANGUAGE plpgsql AS $$
			BEGIN
				IF NEW."MemberId" IS NOT NULL THEN
					IF TG_OP = 'INSERT' AND EXISTS (
						SELECT 1 FROM "AppSchoolCpdPeriods" p WHERE p."TenantId" = NEW."TenantId"
					) THEN
						RAISE EXCEPTION 'Legacy CPD creation is closed for this school';
					END IF;
					SELECT m."TeacherEmployeeId" INTO STRICT NEW."EmployeeId"
					FROM "AppTeacherPilotMembers" m
					WHERE m."TenantId" = NEW."TenantId" AND m."Id" = NEW."MemberId";
				END IF;
				RETURN NEW;
			END;
			$$;

			CREATE TRIGGER school_cpd_legacy_employee_identity
			BEFORE INSERT OR UPDATE ON "AppTeacherCpdClaims"
			FOR EACH ROW EXECUTE FUNCTION school_cpd_preserve_member_identity();
			""");

	private static void RemoveLegacyCpdEmployeeIdentityFence(MigrationBuilder migrationBuilder) =>
		migrationBuilder.Sql(
			"""
			DO $$
			BEGIN
				IF EXISTS (SELECT 1 FROM "AppTeacherCpdClaims" WHERE "PeriodId" IS NOT NULL) THEN
					RAISE EXCEPTION 'Disable the school CPD workspace without downgrading the schema after records have been attributed';
				END IF;
			END;
			$$;
			DROP TRIGGER school_cpd_legacy_employee_identity ON "AppTeacherCpdClaims";
			DROP FUNCTION school_cpd_preserve_member_identity();
			""");
}
