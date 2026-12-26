using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261225090000_AddAudienceRuleConjunctions")]
public class AddAudienceRuleConjunctions : Migration
{
    private static readonly string[] Tables = ["AppGroupStudentRules", "AppGroupEmployeeRules"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var table in Tables)
        {
            migrationBuilder.AddColumn<int>(
                name: "Conjunction", table: table, type: "integer", nullable: false, defaultValue: 0);
            migrationBuilder.AddColumn<int>(
                name: "Position", table: table, type: "integer", nullable: false, defaultValue: 0);

            // Existing rules were all AND, so a stable order is sufficient for older groups.
            migrationBuilder.Sql($"""
                UPDATE "{table}" AS rules
                SET "Position" = ordered.position
                FROM (
                    SELECT "Id", (ROW_NUMBER() OVER (PARTITION BY "GroupId", "SelectionType" ORDER BY "Id") - 1)::integer AS position
                    FROM "{table}"
                ) AS ordered
                WHERE rules."Id" = ordered."Id";
                """);
        }
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var table in Tables)
        {
            migrationBuilder.DropColumn(name: "Conjunction", table: table);
            migrationBuilder.DropColumn(name: "Position", table: table);
        }
    }
}
