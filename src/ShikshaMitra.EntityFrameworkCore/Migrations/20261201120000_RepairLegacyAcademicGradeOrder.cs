using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261201120000_RepairLegacyAcademicGradeOrder")]
public class RepairLegacyAcademicGradeOrder : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			WITH catalog_stages AS (
				SELECT "Id", "EducationMediumId", "SortOrder", "Name", "CreationTime", "TenantId",
					CASE lower(btrim("Name"))
						WHEN 'pre-primary' THEN 0
						WHEN 'primary' THEN 1
						WHEN 'secondary' THEN 2
						WHEN 'higher secondary' THEN 3
					END AS grade_rank
				FROM "academic_EducationMediumStages"
				WHERE NOT "IsDeleted"
			), positions AS (
				SELECT "Id", "SortOrder",
					row_number() OVER (siblings ORDER BY "SortOrder", "Name", "Id") AS saved_position,
					row_number() OVER (siblings ORDER BY "CreationTime", "Id") AS creation_position,
					row_number() OVER (siblings ORDER BY grade_rank, "Id") AS grade_position,
					"EducationMediumId", "TenantId"
				FROM catalog_stages
				WHERE grade_rank IS NOT NULL
				WINDOW siblings AS (PARTITION BY "TenantId", "EducationMediumId")
			), legacy_groups AS (
				SELECT "TenantId", "EducationMediumId"
				FROM positions
				GROUP BY "TenantId", "EducationMediumId"
				HAVING bool_and(saved_position = creation_position)
					AND bool_or(saved_position <> grade_position)
					AND count(*) = count(DISTINCT "SortOrder")
			)
			UPDATE "academic_EducationMediumStages" AS stage
			SET "SortOrder" = slot."SortOrder"
			FROM positions AS ranked
			JOIN legacy_groups AS legacy ON legacy."EducationMediumId" = ranked."EducationMediumId"
				AND legacy."TenantId" IS NOT DISTINCT FROM ranked."TenantId"
			JOIN positions AS slot ON slot."EducationMediumId" = ranked."EducationMediumId"
				AND slot."TenantId" IS NOT DISTINCT FROM ranked."TenantId"
				AND slot.saved_position = ranked.grade_position
			WHERE stage."Id" = ranked."Id" AND stage."SortOrder" <> slot."SortOrder";

			WITH catalog_standards AS (
				SELECT "Id", "EducationMediumStageId", "SortOrder", "Name", "CreationTime", "TenantId",
					CASE lower(btrim("Name"))
						WHEN 'nursery' THEN 0
						WHEN 'lkg' THEN 1
						WHEN 'ukg' THEN 2
						ELSE 2 + substring(lower(btrim("Name")) FROM '^(?:class[[:space:]]+)?(0?[1-9]|1[0-2])$')::integer
					END AS grade_rank
				FROM "academic_Standards"
				WHERE NOT "IsDeleted"
			), positions AS (
				SELECT "Id", "SortOrder",
					row_number() OVER (siblings ORDER BY "SortOrder", "Name", "Id") AS saved_position,
					row_number() OVER (siblings ORDER BY "CreationTime", "Id") AS creation_position,
					row_number() OVER (siblings ORDER BY grade_rank, "SortOrder", "Id") AS grade_position,
					"EducationMediumStageId", "TenantId"
				FROM catalog_standards
				WHERE grade_rank IS NOT NULL
				WINDOW siblings AS (PARTITION BY "TenantId", "EducationMediumStageId")
			), legacy_groups AS (
				SELECT "TenantId", "EducationMediumStageId"
				FROM positions
				GROUP BY "TenantId", "EducationMediumStageId"
				HAVING bool_and(saved_position = creation_position)
					AND bool_or(saved_position <> grade_position)
					AND count(*) = count(DISTINCT "SortOrder")
			)
			UPDATE "academic_Standards" AS standard
			SET "SortOrder" = slot."SortOrder"
			FROM positions AS ranked
			JOIN legacy_groups AS legacy ON legacy."EducationMediumStageId" = ranked."EducationMediumStageId"
				AND legacy."TenantId" IS NOT DISTINCT FROM ranked."TenantId"
			JOIN positions AS slot ON slot."EducationMediumStageId" = ranked."EducationMediumStageId"
				AND slot."TenantId" IS NOT DISTINCT FROM ranked."TenantId"
				AND slot.saved_position = ranked.grade_position
			WHERE standard."Id" = ranked."Id" AND standard."SortOrder" <> slot."SortOrder";
			""");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		// The corrected order is tenant data and may have been explicitly reordered after this migration.
	}
}
