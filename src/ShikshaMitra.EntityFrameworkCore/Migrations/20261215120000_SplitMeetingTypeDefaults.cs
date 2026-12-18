using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ShikshaMitra.EntityFrameworkCore.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261215120000_SplitMeetingTypeDefaults")]
public class SplitMeetingTypeDefaults : Migration
{
    private const string DefaultFilter = "\"IsDeleted\" = FALSE AND \"IsActive\" = TRUE AND \"IsDefault\" = TRUE";
    private const string DefaultIndex = "UX_EventType_Default";
    private const string Table = "AppEventTypes";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(DefaultIndex, Table);
        migrationBuilder.CreateIndex(DefaultIndex, Table, new[] { "TenantId", "IsMeeting", "IsDefault" },
            unique: true, filter: DefaultFilter);

        // Existing meeting types were protected against deletion before being managed in their own catalog.
        migrationBuilder.Sql("""
            UPDATE "AppEventTypes" SET "HasBeenUsed" = TRUE WHERE "IsMeeting" = TRUE AND "IsDeleted" = FALSE;

            WITH ranked AS (
                SELECT "Id", ROW_NUMBER() OVER (
                    PARTITION BY "TenantId", "IsMeeting"
                    ORDER BY "IsDefault" DESC, "NormalizedName", "Id"
                ) AS position
                FROM "AppEventTypes" WHERE "IsDeleted" = FALSE AND "IsActive" = TRUE
            )
            UPDATE "AppEventTypes" AS category
            SET "IsDefault" = TRUE
            FROM ranked
            WHERE category."Id" = ranked."Id" AND ranked.position = 1 AND NOT category."IsDefault";
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(DefaultIndex, Table);
        migrationBuilder.Sql("""
            WITH ranked AS (
                SELECT "Id", ROW_NUMBER() OVER (PARTITION BY "TenantId" ORDER BY "IsMeeting", "Id") AS position
                FROM "AppEventTypes"
                WHERE "IsDeleted" = FALSE AND "IsActive" = TRUE AND "IsDefault" = TRUE
            )
            UPDATE "AppEventTypes" AS category
            SET "IsDefault" = FALSE
            FROM ranked
            WHERE category."Id" = ranked."Id" AND ranked.position > 1;
            """);
        migrationBuilder.CreateIndex(DefaultIndex, Table, new[] { "TenantId", "IsDefault" },
            unique: true, filter: DefaultFilter);
    }
}
