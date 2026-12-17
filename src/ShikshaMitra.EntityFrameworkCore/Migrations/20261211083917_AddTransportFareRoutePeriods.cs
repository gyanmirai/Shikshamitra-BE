using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddTransportFareRoutePeriods : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppTransportFareRoutePeriods",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
                    AcademicMediumId = table.Column<Guid>(type: "uuid", nullable: false),
                    RouteId = table.Column<Guid>(type: "uuid", nullable: false),
                    FarePeriod = table.Column<int>(type: "integer", nullable: false),
                    ExtraProperties = table.Column<string>(type: "text", nullable: false),
                    ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastModifierId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    DeleterId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletionTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppTransportFareRoutePeriods", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportFareRoutePeriods_TenantId_AcademicYearId_Academ~",
                table: "AppTransportFareRoutePeriods",
                columns: new[] { "TenantId", "AcademicYearId", "AcademicMediumId", "RouteId" },
                unique: true);

            // Every persisted route fare previously used the school-wide period, including both sides of a combined fare.
            migrationBuilder.Sql("""
                WITH fare_routes AS (
                    SELECT DISTINCT fare."TenantId", fare."AcademicYearId", fare."AcademicMediumId", route."RouteId"
                    FROM "AppTransportFareRules" AS fare
                    CROSS JOIN LATERAL (VALUES (fare."RouteId"), (fare."PickupRouteId"), (fare."DropRouteId")) AS route("RouteId")
                    WHERE NOT fare."IsDeleted" AND fare."AcademicMediumId" IS NOT NULL AND route."RouteId" IS NOT NULL
                )
                INSERT INTO "AppTransportFareRoutePeriods"
                    ("Id", "TenantId", "AcademicYearId", "AcademicMediumId", "RouteId", "FarePeriod", "ExtraProperties",
                     "ConcurrencyStamp", "CreationTime")
                SELECT gen_random_uuid(), route."TenantId", route."AcademicYearId", route."AcademicMediumId", route."RouteId",
                       settings."FarePeriod", '{}', replace(gen_random_uuid()::text, '-', ''), CURRENT_TIMESTAMP
                FROM fare_routes AS route
                INNER JOIN "AppTransportFareSessions" AS settings ON settings."TenantId" IS NOT DISTINCT FROM route."TenantId"
                    AND settings."AcademicYearId" = route."AcademicYearId" AND NOT settings."IsDeleted";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppTransportFareRoutePeriods");
        }
    }
}
