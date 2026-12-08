namespace ShikshaMitra.Migrations;

public partial class AddStudentGrUniquenessScopes
{
	private const string GrScopeChangeFunctions = """
		CREATE FUNCTION app_student_gr_validate_section_change(tenant_id uuid, board_id uuid, stage_id uuid) RETURNS void LANGUAGE plpgsql AS $$
		DECLARE
			identifier record;
		BEGIN
			PERFORM app_student_gr_lock(tenant_id);
			IF NOT EXISTS (
				SELECT 1 FROM app_student_gr_scope(tenant_id, board_id, stage_id) scope
				INNER JOIN "AppStudentGrUniquenessPolicies" policy ON policy."TenantId" IS NOT DISTINCT FROM tenant_id
					AND policy."BoardKey" = scope.board_key AND NOT policy."IsBoardWide"
			) THEN RETURN; END IF;

			FOR identifier IN
				SELECT s."Id" AS student_id, s."GrNumber" AS number, s."GrNo" AS numeric_number FROM "AppStudents" s
				WHERE s."TenantId" IS NOT DISTINCT FROM tenant_id AND s."AcademicMediumStageId" = stage_id
					AND (s."GrNumber" IS NOT NULL OR s."GrNo" IS NOT NULL)
				UNION
				SELECT a."StudentId", a."Value", NULL FROM "AppStudentIdentifierAllocations" a
				LEFT JOIN "AppStudents" owner ON owner."Id" = a."StudentId" AND owner."TenantId" IS NOT DISTINCT FROM tenant_id
				LEFT JOIN "AppStudentOnboardingCases" c ON c."Id" = a."OnboardingCaseId" AND c."TenantId" IS NOT DISTINCT FROM tenant_id
				WHERE a."TenantId" IS NOT DISTINCT FROM tenant_id AND a."IdentifierType" = 0
					AND COALESCE(owner."AcademicMediumStageId", c."IntendedStageId") = stage_id
			LOOP
				PERFORM app_student_gr_assert_available(tenant_id, identifier.student_id, board_id, stage_id, identifier.number,
					'UX_StudentGrScopeSectionChange');
				IF identifier.numeric_number IS DISTINCT FROM app_student_gr_numeric(identifier.number) THEN
					PERFORM app_student_gr_assert_available(tenant_id, identifier.student_id, board_id, stage_id,
						identifier.numeric_number::text, 'UX_StudentGrScopeSectionChange');
				END IF;
			END LOOP;
		END;
		$$;

		CREATE FUNCTION app_student_gr_check_stage_name() RETURNS trigger LANGUAGE plpgsql AS $$
		DECLARE
			placement record;
		BEGIN
			SELECT b."Id" AS board_id, b."Type" AS board_type, m."Name" AS medium_name INTO placement
			FROM "academic_EducationMediums" m INNER JOIN "academic_EducationBoards" b ON b."Id" = m."EducationBoardId"
			WHERE m."Id" = NEW."EducationMediumId";
			IF FOUND AND app_student_gr_section_key(NEW."Name", placement.board_type, placement.medium_name)
				IS DISTINCT FROM app_student_gr_section_key(OLD."Name", placement.board_type, placement.medium_name) THEN
				PERFORM app_student_gr_validate_section_change(NEW."TenantId", placement.board_id, NEW."Id");
			END IF;
			RETURN NEW;
		END;
		$$;

		CREATE FUNCTION app_student_gr_check_medium_name() RETURNS trigger LANGUAGE plpgsql AS $$
		DECLARE
			changed_stage uuid;
		BEGIN
			FOR changed_stage IN
				SELECT s."Id" FROM "academic_EducationMediumStages" s
				INNER JOIN "academic_EducationBoards" b ON b."Id" = NEW."EducationBoardId"
				WHERE s."EducationMediumId" = NEW."Id" AND app_student_gr_section_key(s."Name", b."Type", NEW."Name")
					IS DISTINCT FROM app_student_gr_section_key(s."Name", b."Type", OLD."Name")
			LOOP
				PERFORM app_student_gr_validate_section_change(NEW."TenantId", NEW."EducationBoardId", changed_stage);
			END LOOP;
			RETURN NEW;
		END;
		$$;

		CREATE FUNCTION app_student_gr_check_board_key() RETURNS trigger LANGUAGE plpgsql AS $$
		DECLARE
			old_key text := app_student_gr_board_key(OLD."Type", OLD."ExtraProperties");
			new_key text := app_student_gr_board_key(NEW."Type", NEW."ExtraProperties");
		BEGIN
			IF old_key IS NOT DISTINCT FROM new_key THEN RETURN NEW; END IF;
			PERFORM app_student_gr_lock(NEW."TenantId");
			IF EXISTS (SELECT 1 FROM "AppStudentGrUniquenessPolicies" p
				WHERE p."TenantId" IS NOT DISTINCT FROM NEW."TenantId" AND p."BoardKey" IN (old_key, new_key))
				AND EXISTS (
					SELECT 1 FROM "AppStudents" s WHERE s."AcademicBoardId" = NEW."Id"
						AND s."TenantId" IS NOT DISTINCT FROM NEW."TenantId" AND (s."GrNumber" IS NOT NULL OR s."GrNo" IS NOT NULL)
					UNION ALL
					SELECT 1 FROM "AppStudentIdentifierAllocations" a
					LEFT JOIN "AppStudents" owner ON owner."Id" = a."StudentId" AND owner."TenantId" IS NOT DISTINCT FROM NEW."TenantId"
					LEFT JOIN "AppStudentOnboardingCases" c ON c."Id" = a."OnboardingCaseId" AND c."TenantId" IS NOT DISTINCT FROM NEW."TenantId"
					WHERE a."TenantId" IS NOT DISTINCT FROM NEW."TenantId" AND a."IdentifierType" = 0
						AND COALESCE(owner."AcademicBoardId", c."IntendedBoardId") = NEW."Id"
				) THEN
				RAISE unique_violation USING MESSAGE = 'This board has assigned or reserved GR numbers.',
					CONSTRAINT = 'UX_StudentGrScopeBoardChange';
			END IF;
			RETURN NEW;
		END;
		$$;

		CREATE TRIGGER "TR_StudentGrStageNameScope" AFTER UPDATE OF "Name" ON "academic_EducationMediumStages"
			FOR EACH ROW WHEN (NEW."Name" IS DISTINCT FROM OLD."Name") EXECUTE FUNCTION app_student_gr_check_stage_name();
		CREATE TRIGGER "TR_StudentGrMediumNameScope" AFTER UPDATE OF "Name" ON "academic_EducationMediums"
			FOR EACH ROW WHEN (NEW."Name" IS DISTINCT FROM OLD."Name") EXECUTE FUNCTION app_student_gr_check_medium_name();
		CREATE TRIGGER "TR_StudentGrBoardKeyScope" AFTER UPDATE OF "Type", "ExtraProperties" ON "academic_EducationBoards"
			FOR EACH ROW EXECUTE FUNCTION app_student_gr_check_board_key();
		""";

	private const string DropGrScopeChangeFunctions = """
		DROP TRIGGER "TR_StudentGrBoardKeyScope" ON "academic_EducationBoards";
		DROP TRIGGER "TR_StudentGrMediumNameScope" ON "academic_EducationMediums";
		DROP TRIGGER "TR_StudentGrStageNameScope" ON "academic_EducationMediumStages";
		DROP FUNCTION app_student_gr_check_board_key();
		DROP FUNCTION app_student_gr_check_medium_name();
		DROP FUNCTION app_student_gr_check_stage_name();
		DROP FUNCTION app_student_gr_validate_section_change(uuid, uuid, uuid);
		""";
}
