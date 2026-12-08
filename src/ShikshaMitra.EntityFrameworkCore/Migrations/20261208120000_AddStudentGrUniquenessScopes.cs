using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261208120000_AddStudentGrUniquenessScopes")]
public partial class AddStudentGrUniquenessScopes : Migration
{
	private const string StudentGrIndex = "IX_AppStudents_TenantId_GrNumber";
	private const string IdentifierValueIndex = "IX_AppStudentIdentifierAllocations_TenantId_IdentifierType_Val~";
	private const string AllocationGrIndex = "IX_AppStudentIdentifierAllocations_TenantId_Value";

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "AppStudentGrUniquenessPolicies",
			columns: table => new
			{
				Id = table.Column<Guid>(type: "uuid", nullable: false),
				TenantId = table.Column<Guid>(type: "uuid", nullable: true),
				BoardKey = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
				IsBoardWide = table.Column<bool>(type: "boolean", nullable: false),
				ExtraProperties = table.Column<string>(type: "text", nullable: false),
				ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
			},
			constraints: table => table.PrimaryKey("PK_AppStudentGrUniquenessPolicies", row => row.Id));
		migrationBuilder.CreateIndex(
			name: "IX_AppStudentGrUniquenessPolicies_TenantId_BoardKey",
			table: "AppStudentGrUniquenessPolicies",
			columns: new[] { "TenantId", "BoardKey" },
			unique: true).Annotation("Npgsql:NullsDistinct", false);

		migrationBuilder.DropIndex(StudentGrIndex, "AppStudents");
		migrationBuilder.CreateIndex(StudentGrIndex, "AppStudents", new[] { "TenantId", "GrNumber" }, filter: "\"GrNumber\" IS NOT NULL");
		migrationBuilder.DropIndex(IdentifierValueIndex, "AppStudentIdentifierAllocations");
		migrationBuilder.CreateIndex(IdentifierValueIndex, "AppStudentIdentifierAllocations",
			new[] { "TenantId", "IdentifierType", "Value" }, unique: true, filter: "\"IdentifierType\" <> 0");
		migrationBuilder.CreateIndex(AllocationGrIndex, "AppStudentIdentifierAllocations",
			new[] { "TenantId", "Value" }, filter: "\"IdentifierType\" = 0");
		migrationBuilder.Sql(GrUniquenessFunctions);
		migrationBuilder.Sql(GrScopeChangeFunctions);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql(DropGrScopeChangeFunctions);
		migrationBuilder.Sql(DropGrUniquenessFunctions);
		migrationBuilder.DropIndex(StudentGrIndex, "AppStudents");
		migrationBuilder.CreateIndex(StudentGrIndex, "AppStudents", new[] { "TenantId", "GrNumber" }, unique: true, filter: "\"GrNumber\" IS NOT NULL");
		migrationBuilder.DropIndex(AllocationGrIndex, "AppStudentIdentifierAllocations");
		migrationBuilder.DropIndex(IdentifierValueIndex, "AppStudentIdentifierAllocations");
		migrationBuilder.CreateIndex(IdentifierValueIndex, "AppStudentIdentifierAllocations",
			new[] { "TenantId", "IdentifierType", "Value" }, unique: true);
		migrationBuilder.DropTable("AppStudentGrUniquenessPolicies");
	}
}
