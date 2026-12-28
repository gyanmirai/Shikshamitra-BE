using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261225090000_IndexStudentAttendancePlacementDivisions")]
public class IndexStudentAttendancePlacementDivisions : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<Guid[]>("AttendancePlacementDivisionIds", "AppStudentEnrollments", type: "uuid[]", nullable: true);
		migrationBuilder.Sql("""
			UPDATE "AppStudentEnrollments" enrollment
			SET "AttendancePlacementDivisionIds" = ARRAY(
				SELECT DISTINCT (placement->>'DivisionId')::uuid
				FROM jsonb_array_elements(enrollment."AttendancePlacementHistoryJson"::jsonb) placement
				WHERE placement->>'DivisionId' IS NOT NULL)
			""");
		migrationBuilder.AlterColumn<Guid[]>("AttendancePlacementDivisionIds", "AppStudentEnrollments", type: "uuid[]", nullable: false,
			oldClrType: typeof(Guid[]), oldType: "uuid[]", oldNullable: true);
		migrationBuilder.CreateIndex("IX_StudentEnrollment_AttendancePlacementDivisions", "AppStudentEnrollments", "AttendancePlacementDivisionIds")
			.Annotation("Npgsql:IndexMethod", "gin");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex("IX_StudentEnrollment_AttendancePlacementDivisions", "AppStudentEnrollments");
		migrationBuilder.DropColumn("AttendancePlacementDivisionIds", "AppStudentEnrollments");
	}
}
