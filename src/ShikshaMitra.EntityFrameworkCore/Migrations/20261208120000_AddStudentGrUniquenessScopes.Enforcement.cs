namespace ShikshaMitra.Migrations;

public partial class AddStudentGrUniquenessScopes
{
	private const string GrUniquenessFunctions = """
		CREATE FUNCTION app_student_gr_lock(tenant_id uuid) RETURNS void LANGUAGE sql VOLATILE AS $$
			SELECT pg_advisory_xact_lock(hashtextextended('student-gr:' || COALESCE(tenant_id::text, 'host'), 0));
		$$;

		CREATE FUNCTION app_student_gr_numeric(value text) RETURNS integer LANGUAGE plpgsql IMMUTABLE STRICT AS $$
		BEGIN
			IF btrim(value) ~ '^[+-]?[0-9]+$' AND length(value) <= 100 THEN
				IF value::numeric BETWEEN -2147483648 AND 2147483647 THEN RETURN value::integer; END IF;
			END IF;
			RETURN NULL;
		END;
		$$;

		CREATE FUNCTION app_student_gr_board_key(board_type integer, extra_properties text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
			SELECT board_type::text || ':' || lower(btrim(COALESCE(extra_properties::jsonb ->> 'CustomName', '')));
		$$;

		CREATE FUNCTION app_student_gr_section_key(stage_name text, board_type integer, medium_name text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
			SELECT NULLIF(lower(btrim(CASE
				WHEN lower(left(stage_name, length(label.prefix))) = lower(label.prefix)
				THEN substr(stage_name, length(label.prefix) + 1)
				ELSE stage_name END)), '')
			FROM (SELECT (CASE board_type WHEN 0 THEN 'CBSE' WHEN 1 THEN 'GSEB' ELSE board_type::text END)
				|| ' - ' || medium_name || ' - ' AS prefix) label;
		$$;

		CREATE FUNCTION app_student_gr_scope(tenant_id uuid, board_id uuid, stage_id uuid)
		RETURNS TABLE (board_key text, section_key text) LANGUAGE sql STABLE AS $$
			SELECT app_student_gr_board_key(board."Type", board."ExtraProperties"),
				CASE WHEN medium."Id" IS NOT NULL THEN app_student_gr_section_key(stage."Name", board."Type", medium."Name") END
			FROM "academic_EducationBoards" board
			LEFT JOIN "academic_EducationMediumStages" stage ON stage."Id" = stage_id
				AND stage."TenantId" IS NOT DISTINCT FROM tenant_id
			LEFT JOIN "academic_EducationMediums" medium ON medium."Id" = stage."EducationMediumId"
				AND medium."EducationBoardId" = board."Id" AND medium."TenantId" IS NOT DISTINCT FROM tenant_id
			WHERE board."Id" = board_id AND board."TenantId" IS NOT DISTINCT FROM tenant_id;
		$$;

		CREATE FUNCTION app_student_gr_effective_scope(tenant_id uuid, board_id uuid, stage_id uuid) RETURNS jsonb LANGUAGE sql STABLE AS $$
			SELECT jsonb_build_array(scope.board_key, policy."IsBoardWide",
				CASE WHEN NOT policy."IsBoardWide" THEN scope.section_key END)
			FROM app_student_gr_scope(tenant_id, board_id, stage_id) scope
			INNER JOIN "AppStudentGrUniquenessPolicies" policy ON policy."TenantId" IS NOT DISTINCT FROM tenant_id
				AND policy."BoardKey" = scope.board_key;
		$$;

		CREATE FUNCTION app_student_gr_assert_available(tenant_id uuid, student_id uuid, board_id uuid, stage_id uuid, input_value text,
			constraint_name text DEFAULT 'UX_StudentGrNumberScope')
		RETURNS void LANGUAGE plpgsql VOLATILE AS $$
		DECLARE
			input_board text;
			input_section text;
			board_wide boolean;
			input_number integer := app_student_gr_numeric(input_value);
		BEGIN
			IF input_value IS NULL THEN RETURN; END IF;
			SELECT scope.board_key, scope.section_key, policy."IsBoardWide" INTO input_board, input_section, board_wide
			FROM app_student_gr_scope(tenant_id, board_id, stage_id) scope
			LEFT JOIN "AppStudentGrUniquenessPolicies" policy ON policy."TenantId" IS NOT DISTINCT FROM tenant_id
				AND policy."BoardKey" = scope.board_key;

			IF EXISTS (
				SELECT 1 FROM (
					SELECT s."AcademicBoardId" AS board_id, s."AcademicMediumStageId" AS stage_id, false AS admission_number
					FROM "AppStudents" s
					WHERE s."TenantId" IS NOT DISTINCT FROM tenant_id AND s."Id" <> student_id
						AND (s."GrNumber" = input_value OR input_number IS NOT NULL AND
							(s."GrNo" = input_number OR app_student_gr_numeric(s."GrNumber") = input_number))
					UNION ALL
					SELECT COALESCE(owner."AcademicBoardId", c."IntendedBoardId"),
						COALESCE(owner."AcademicMediumStageId", c."IntendedStageId"), a."IdentifierType" = 1
					FROM "AppStudentIdentifierAllocations" a
					LEFT JOIN "AppStudents" owner ON owner."Id" = a."StudentId" AND owner."TenantId" IS NOT DISTINCT FROM tenant_id
					LEFT JOIN "AppStudentOnboardingCases" c ON c."Id" = a."OnboardingCaseId" AND c."TenantId" IS NOT DISTINCT FROM tenant_id
					WHERE a."TenantId" IS NOT DISTINCT FROM tenant_id
						AND (a."IdentifierType" = 0 AND a."StudentId" <> student_id OR a."IdentifierType" = 1 AND a."Status" <> 2)
						AND (a."Value" = input_value OR input_number IS NOT NULL AND app_student_gr_numeric(a."Value") = input_number)
				) other
				LEFT JOIN LATERAL app_student_gr_scope(tenant_id, other.board_id, other.stage_id) scope ON true
				WHERE other.admission_number OR board_wide IS NULL OR scope.board_key IS NULL
					OR scope.board_key = input_board AND (board_wide OR input_section IS NULL
						OR scope.section_key IS NULL OR scope.section_key = input_section)
			) THEN
				RAISE unique_violation USING MESSAGE = 'This GR number is already assigned or reserved.',
					CONSTRAINT = constraint_name;
			END IF;
		END;
		$$;

		CREATE FUNCTION app_student_gr_check_student() RETURNS trigger LANGUAGE plpgsql AS $$
		DECLARE
			placement_changed boolean := false;
			reserved_value text;
		BEGIN
			IF TG_OP = 'UPDATE' THEN
				placement_changed := (NEW."TenantId", NEW."AcademicBoardId", NEW."AcademicMediumStageId") IS DISTINCT FROM
					(OLD."TenantId", OLD."AcademicBoardId", OLD."AcademicMediumStageId");
				IF NOT placement_changed AND (NEW."GrNumber", NEW."GrNo") IS NOT DISTINCT FROM (OLD."GrNumber", OLD."GrNo") THEN
					RETURN NEW;
				END IF;
				IF placement_changed THEN PERFORM app_student_gr_lock(NEW."TenantId"); END IF;
				IF placement_changed AND NEW."TenantId" IS NOT DISTINCT FROM OLD."TenantId" THEN
					placement_changed := app_student_gr_effective_scope(NEW."TenantId", NEW."AcademicBoardId", NEW."AcademicMediumStageId")
						IS DISTINCT FROM app_student_gr_effective_scope(OLD."TenantId", OLD."AcademicBoardId", OLD."AcademicMediumStageId");
				END IF;
				IF NOT placement_changed AND (NEW."GrNumber", NEW."GrNo") IS NOT DISTINCT FROM (OLD."GrNumber", OLD."GrNo") THEN
					RETURN NEW;
				END IF;
			END IF;
			IF NOT placement_changed AND NEW."GrNumber" IS NULL AND NEW."GrNo" IS NULL THEN RETURN NEW; END IF;

			PERFORM app_student_gr_lock(NEW."TenantId");
			PERFORM app_student_gr_assert_available(NEW."TenantId", NEW."Id", NEW."AcademicBoardId", NEW."AcademicMediumStageId", NEW."GrNumber");
			IF NEW."GrNo" IS DISTINCT FROM app_student_gr_numeric(NEW."GrNumber") THEN
				PERFORM app_student_gr_assert_available(NEW."TenantId", NEW."Id", NEW."AcademicBoardId", NEW."AcademicMediumStageId", NEW."GrNo"::text);
			END IF;
			IF placement_changed THEN
				FOR reserved_value IN SELECT a."Value" FROM "AppStudentIdentifierAllocations" a
					WHERE a."TenantId" IS NOT DISTINCT FROM NEW."TenantId" AND a."StudentId" = NEW."Id" AND a."IdentifierType" = 0
				LOOP
					PERFORM app_student_gr_assert_available(NEW."TenantId", NEW."Id", NEW."AcademicBoardId", NEW."AcademicMediumStageId", reserved_value);
				END LOOP;
			END IF;
			RETURN NEW;
		END;
		$$;

		CREATE FUNCTION app_student_gr_check_allocation() RETURNS trigger LANGUAGE plpgsql AS $$
		DECLARE
			board_id uuid;
			stage_id uuid;
		BEGIN
			IF NEW."IdentifierType" NOT IN (0, 1) THEN RETURN NEW; END IF;
			IF TG_OP = 'UPDATE' AND (NEW."TenantId", NEW."StudentId", NEW."OnboardingCaseId", NEW."IdentifierType", NEW."Value")
				IS NOT DISTINCT FROM (OLD."TenantId", OLD."StudentId", OLD."OnboardingCaseId", OLD."IdentifierType", OLD."Value")
				AND (NEW."IdentifierType" = 0 OR NEW."Status" = OLD."Status") THEN RETURN NEW; END IF;
			PERFORM app_student_gr_lock(NEW."TenantId");
			IF NEW."IdentifierType" = 1 THEN RETURN NEW; END IF;
			SELECT COALESCE(owner."AcademicBoardId", c."IntendedBoardId"), COALESCE(owner."AcademicMediumStageId", c."IntendedStageId")
				INTO board_id, stage_id FROM "AppStudentOnboardingCases" c
				LEFT JOIN "AppStudents" owner ON owner."Id" = NEW."StudentId" AND owner."TenantId" IS NOT DISTINCT FROM NEW."TenantId"
				WHERE c."Id" = NEW."OnboardingCaseId" AND c."TenantId" IS NOT DISTINCT FROM NEW."TenantId";
			PERFORM app_student_gr_assert_available(NEW."TenantId", NEW."StudentId", board_id, stage_id, NEW."Value");
			RETURN NEW;
		END;
		$$;

		CREATE TRIGGER "TR_StudentGrNumberScope" BEFORE INSERT OR UPDATE OF "GrNumber", "GrNo", "AcademicBoardId", "AcademicMediumStageId", "TenantId"
			ON "AppStudents" FOR EACH ROW EXECUTE FUNCTION app_student_gr_check_student();
		CREATE TRIGGER "TR_StudentGrAllocationScope" BEFORE INSERT OR UPDATE OF "Value", "StudentId", "IdentifierType", "OnboardingCaseId", "TenantId", "Status"
			ON "AppStudentIdentifierAllocations" FOR EACH ROW EXECUTE FUNCTION app_student_gr_check_allocation();
		""";

	private const string DropGrUniquenessFunctions = """
		DROP TRIGGER "TR_StudentGrAllocationScope" ON "AppStudentIdentifierAllocations";
		DROP TRIGGER "TR_StudentGrNumberScope" ON "AppStudents";
		DROP FUNCTION app_student_gr_check_allocation();
		DROP FUNCTION app_student_gr_check_student();
		DROP FUNCTION app_student_gr_assert_available(uuid, uuid, uuid, uuid, text, text);
		DROP FUNCTION app_student_gr_effective_scope(uuid, uuid, uuid);
		DROP FUNCTION app_student_gr_scope(uuid, uuid, uuid);
		DROP FUNCTION app_student_gr_section_key(text, integer, text);
		DROP FUNCTION app_student_gr_board_key(integer, text);
		DROP FUNCTION app_student_gr_numeric(text);
		DROP FUNCTION app_student_gr_lock(uuid);
		""";
}
