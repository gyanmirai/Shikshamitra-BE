using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddAdmissionBoardWiseNumbering : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AppAdmissionApplicationNumberingRules_StoredTenantId_Version",
                table: "AppAdmissionApplicationNumberingRules");

            migrationBuilder.AddColumn<int>(
                name: "BoardType",
                table: "AppAdmissionApplicationNumberingRules",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Kind",
                table: "AppAdmissionApplicationNumberingRules",
                type: "integer",
                nullable: false,
                defaultValue: 1); // Existing rules have always configured Registration (Application) numbers.

            migrationBuilder.AlterColumn<string>(
                name: "ScopeKey",
                table: "AppAdmissionApplicationNumberCounters",
                type: "character varying(80)",
                maxLength: 80,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(48)",
                oldMaxLength: 48);

            migrationBuilder.CreateIndex(
                name: "IX_AppAdmissionApplicationNumberingRules_StoredTenantId_Kind_B~",
                table: "AppAdmissionApplicationNumberingRules",
                columns: new[] { "StoredTenantId", "Kind", "BoardType", "Version" });

            migrationBuilder.CreateIndex(
                name: "IX_AppAdmissionApplicationNumberingRules_StoredTenantId_Kind_V~",
                table: "AppAdmissionApplicationNumberingRules",
                columns: new[] { "StoredTenantId", "Kind", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM "AppAdmissionApplicationNumberingRules" WHERE "Kind" <> 1 OR "BoardType" IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM "AppAdmissionApplicationNumberCounters" WHERE "ScopeKey" LIKE 'i:%' OR "ScopeKey" LIKE 'b%:%') THEN
                        RAISE EXCEPTION 'Cannot downgrade admission numbering after Inquiry or Board-wise configuration has been used.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropIndex(
                name: "IX_AppAdmissionApplicationNumberingRules_StoredTenantId_Kind_B~",
                table: "AppAdmissionApplicationNumberingRules");

            migrationBuilder.DropIndex(
                name: "IX_AppAdmissionApplicationNumberingRules_StoredTenantId_Kind_V~",
                table: "AppAdmissionApplicationNumberingRules");

            migrationBuilder.DropColumn(
                name: "BoardType",
                table: "AppAdmissionApplicationNumberingRules");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "AppAdmissionApplicationNumberingRules");

            migrationBuilder.AlterColumn<string>(
                name: "ScopeKey",
                table: "AppAdmissionApplicationNumberCounters",
                type: "character varying(48)",
                maxLength: 48,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(80)",
                oldMaxLength: 80);

            migrationBuilder.CreateIndex(
                name: "IX_AppAdmissionApplicationNumberingRules_StoredTenantId_Version",
                table: "AppAdmissionApplicationNumberingRules",
                columns: new[] { "StoredTenantId", "Version" },
                unique: true);
        }
    }
}
