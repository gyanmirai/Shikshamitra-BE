using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261228190000_AddVerifiedStudentMigrationAccess")]
public class AddVerifiedStudentMigrationAccess : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateIndex(
			name: "IX_AppStudentRecordLegacyOverrides_MigrationVerified",
			table: "AppStudentRecordLegacyOverrides",
			columns: new[] { "TenantId", "StudentId" },
			unique: true,
			filter: "\"Status\" = 'MigrationVerified' AND \"IsDeleted\" = false");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			DO $$ BEGIN
				IF EXISTS (SELECT 1 FROM "AppStudentRecordLegacyOverrides" WHERE "Status" = 'MigrationVerified' AND NOT "IsDeleted") THEN
					RAISE EXCEPTION 'Verified migration access records exist. A forward migration is required.';
				END IF;
			END; $$;
			""");
		migrationBuilder.DropIndex("IX_AppStudentRecordLegacyOverrides_MigrationVerified", "AppStudentRecordLegacyOverrides");
	}
}
