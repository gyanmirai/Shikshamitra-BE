using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261224150000_InitializeStudentDiaryCategories")]
public class InitializeStudentDiaryCategories : Migration
{
	private const string Table = "AppStudentDiaryRemarkCategories";
	private const string Index = "IX_AppStudentDiaryRemarkCategories_TenantId_Name";

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		ReplaceNameIndex(migrationBuilder, "\"IsDeleted\" = false");
		// A school with any existing category history has already made its own catalogue choices.
		// Only initialize schools that have never had a category, including soft-deleted history in the check.
		migrationBuilder.Sql("""
			INSERT INTO "AppStudentDiaryRemarkCategories"
				("Id", "TenantId", "Name", "IsArchived", "SortOrder", "ExtraProperties", "ConcurrencyStamp", "CreationTime", "IsDeleted")
			SELECT md5('student-diary-category:' || tenant."Id"::text || ':' || defaults.name)::uuid,
				tenant."Id", defaults.name, false, defaults.sort_order, '{}', md5(random()::text), now(), false
			FROM "AbpTenants" AS tenant
			CROSS JOIN (VALUES ('ID card', 0), ('Uniform', 1), ('Classroom conduct', 2), ('School rules', 3), ('Other', 4)) AS defaults(name, sort_order)
			WHERE NOT tenant."IsDeleted" AND NOT EXISTS (
				SELECT 1 FROM "AppStudentDiaryRemarkCategories" AS category WHERE category."TenantId" = tenant."Id"
			);
			""");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		// Seeded categories may now be referenced by remarks. Keep their history on rollback.
		ReplaceNameIndex(migrationBuilder, null);
	}

	private static void ReplaceNameIndex(MigrationBuilder migrationBuilder, string? filter)
	{
		migrationBuilder.DropIndex(name: Index, table: Table);
		migrationBuilder.CreateIndex(name: Index, table: Table, columns: ["TenantId", "Name"], unique: true, filter: filter);
	}
}
