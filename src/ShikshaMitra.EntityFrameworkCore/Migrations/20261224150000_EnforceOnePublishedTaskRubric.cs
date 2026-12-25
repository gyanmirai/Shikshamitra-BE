using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261224150000_EnforceOnePublishedTaskRubric")]
public class EnforceOnePublishedTaskRubric : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			WITH ranked AS (
			    SELECT "Id", ROW_NUMBER() OVER (
			        PARTITION BY "TenantId", "HomeworkId", "AssignmentId"
			        ORDER BY COALESCE("LastModificationTime", "CreationTime") DESC, "Id" DESC
			    ) AS position
			    FROM "academic_AssessmentRubrics"
			    WHERE "Status" = 1 AND NOT "IsDeleted"
			      AND ("HomeworkId" IS NOT NULL OR "AssignmentId" IS NOT NULL)
			)
			UPDATE "academic_AssessmentRubrics" AS rubric
			SET "Status" = 2, "LastModificationTime" = CURRENT_TIMESTAMP
			FROM ranked WHERE rubric."Id" = ranked."Id" AND ranked.position > 1;
			""");
		migrationBuilder.CreateIndex(
			name: "UX_AssessmentRubrics_PublishedHomework", table: "academic_AssessmentRubrics",
			column: "HomeworkId", unique: true,
			filter: "\"HomeworkId\" IS NOT NULL AND \"Status\" = 1 AND \"IsDeleted\" = FALSE");
		migrationBuilder.CreateIndex(
			name: "UX_AssessmentRubrics_PublishedAssignment", table: "academic_AssessmentRubrics",
			column: "AssignmentId", unique: true,
			filter: "\"AssignmentId\" IS NOT NULL AND \"Status\" = 1 AND \"IsDeleted\" = FALSE");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex(name: "UX_AssessmentRubrics_PublishedHomework", table: "academic_AssessmentRubrics");
		migrationBuilder.DropIndex(name: "UX_AssessmentRubrics_PublishedAssignment", table: "academic_AssessmentRubrics");
	}
}
