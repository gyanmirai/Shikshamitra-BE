using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class CommunicationSettingsLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PriorityId",
                table: "CommunicationCampaigns",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PriorityId",
                table: "CommunicationApprovalRules",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HasBeenUsed",
                table: "AppHolidayTypes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "AppHolidayTypes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsDefault",
                table: "AppHolidayTypes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedName",
                table: "AppHolidayTypes",
                type: "character varying(300)",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "HasBeenUsed",
                table: "AppEventTypes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "AppEventTypes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsDefault",
                table: "AppEventTypes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsMeeting",
                table: "AppEventTypes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedName",
                table: "AppEventTypes",
                type: "character varying(300)",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "HasBeenUsed",
                table: "AnnouncementTypes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "AnnouncementTypes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsDefault",
                table: "AnnouncementTypes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedName",
                table: "AnnouncementTypes",
                type: "character varying(300)",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "CommunicationPriorities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    HasBeenUsed = table.Column<bool>(type: "boolean", nullable: false),
                    Rank = table.Column<int>(type: "integer", nullable: false),
                    BadgeColor = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    LegacyLevel = table.Column<int>(type: "integer", nullable: true),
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
                    table.PrimaryKey("PK_CommunicationPriorities", x => x.Id);
                    table.CheckConstraint("CK_CommunicationPriority_Rank", "\"Rank\" BETWEEN 1 AND 999");
                });

            migrationBuilder.Sql("""
                UPDATE "AnnouncementTypes" t
                SET "NormalizedName" = upper(btrim(t."AnnouncementTypeName")),
                    "IsActive" = NOT t."IsDeleted",
                    "HasBeenUsed" = EXISTS (
                        SELECT 1 FROM "CommunicationCampaigns" c WHERE c."AnnouncementTypeId" = t."Id");

                UPDATE "AppEventTypes" t
                SET "NormalizedName" = upper(btrim(t."Name")),
                    "IsActive" = NOT t."IsDeleted",
                    "IsMeeting" = lower(btrim(t."Name")) IN ('meeting', 'meeting event'),
                    "HasBeenUsed" = EXISTS (
                        SELECT 1 FROM "AppEvents" e WHERE e."EventTypeId" = t."Id");

                UPDATE "AppHolidayTypes" t
                SET "NormalizedName" = upper(btrim(t."Name")),
                    "IsActive" = NOT t."IsDeleted",
                    "HasBeenUsed" = EXISTS (
                        SELECT 1 FROM "AppHolidays" h WHERE h."HolidayTypeId" = t."Id");

                -- Restore previous assignments recorded by ABP when the current row
                -- no longer points at the type that had been used.
                WITH historical_references AS MATERIALIZED (
                    SELECT DISTINCT p."PropertyName" AS kind,
                        lower(btrim(reference.value, ' "{}')) AS type_id
                    FROM "AbpEntityPropertyChanges" p
                    JOIN "AbpEntityChanges" e ON e."Id" = p."EntityChangeId"
                    CROSS JOIN LATERAL (VALUES (p."OriginalValue"), (p."NewValue")) reference(value)
                    WHERE reference.value IS NOT NULL AND (
                        (p."PropertyName" = 'AnnouncementTypeId' AND e."EntityTypeFullName" = 'ShikshaMitra.Communication.CommunicationCampaign')
                        OR (p."PropertyName" = 'EventTypeId' AND e."EntityTypeFullName" = 'ShikshaMitra.HR.Calendar.Events.Event')
                        OR (p."PropertyName" = 'HolidayTypeId' AND e."EntityTypeFullName" = 'ShikshaMitra.HR.Calendar.Holidays.Holiday')
                    )
                ), announcements_used AS (
                    UPDATE "AnnouncementTypes" t SET "HasBeenUsed" = TRUE
                    FROM historical_references r
                    WHERE r.kind = 'AnnouncementTypeId' AND r.type_id = t."Id"::text AND NOT t."HasBeenUsed"
                ), events_used AS (
                    UPDATE "AppEventTypes" t SET "HasBeenUsed" = TRUE
                    FROM historical_references r
                    WHERE r.kind = 'EventTypeId' AND r.type_id = t."Id"::text AND NOT t."HasBeenUsed"
                )
                UPDATE "AppHolidayTypes" t SET "HasBeenUsed" = TRUE
                FROM historical_references r
                WHERE r.kind = 'HolidayTypeId' AND r.type_id = t."Id"::text AND NOT t."HasBeenUsed";

                -- Promote one representative for each school-wide name. Preserve the other IDs
                -- and their names so announcements already using them still resolve.
                WITH representatives AS (
                    SELECT "Id", row_number() OVER (
                        PARTITION BY "TenantId", "NormalizedName"
                        ORDER BY ("AcademicMediumId" IS NOT NULL), "CreationTime", "Id") AS position
                    FROM "AnnouncementTypes"
                    WHERE NOT "IsDeleted" AND "TenantId" IS NOT NULL
                )
                UPDATE "AnnouncementTypes" t
                SET "AcademicMediumId" = CASE WHEN r.position = 1 THEN NULL ELSE t."AcademicMediumId" END,
                    "IsActive" = r.position = 1
                FROM representatives r
                WHERE r."Id" = t."Id";

                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM "AnnouncementTypes"
                        WHERE NOT "IsDeleted" AND "TenantId" IS NOT NULL AND "AcademicMediumId" IS NULL
                        GROUP BY "TenantId", "NormalizedName" HAVING count(*) > 1
                    ) OR EXISTS (
                        SELECT 1 FROM "AppEventTypes"
                        WHERE NOT "IsDeleted" AND "TenantId" IS NOT NULL
                        GROUP BY "TenantId", "NormalizedName" HAVING count(*) > 1
                    ) OR EXISTS (
                        SELECT 1 FROM "AppHolidayTypes"
                        WHERE NOT "IsDeleted" AND "TenantId" IS NOT NULL
                        GROUP BY "TenantId", "NormalizedName" HAVING count(*) > 1
                    ) THEN
                        RAISE EXCEPTION 'Resolve duplicate Communication setting names within each school before applying this migration.';
                    END IF;
                END;
                $$;

                UPDATE "AnnouncementTypes" t SET "IsDefault" = TRUE
                FROM (SELECT DISTINCT ON ("TenantId") "Id"
                    FROM "AnnouncementTypes" WHERE "IsActive" AND "TenantId" IS NOT NULL AND "AcademicMediumId" IS NULL
                    ORDER BY "TenantId", "CreationTime", "Id") chosen
                WHERE t."Id" = chosen."Id";

                UPDATE "AppEventTypes" t SET "IsDefault" = TRUE
                FROM (SELECT DISTINCT ON ("TenantId") "Id"
                    FROM "AppEventTypes" WHERE "IsActive" AND "TenantId" IS NOT NULL
                    ORDER BY "TenantId", "CreationTime", "Id") chosen
                WHERE t."Id" = chosen."Id";

                UPDATE "AppHolidayTypes" t SET "IsDefault" = TRUE
                FROM (SELECT DISTINCT ON ("TenantId") "Id"
                    FROM "AppHolidayTypes" WHERE "IsActive" AND "TenantId" IS NOT NULL
                    ORDER BY "TenantId", "CreationTime", "Id") chosen
                WHERE t."Id" = chosen."Id";

                INSERT INTO "CommunicationPriorities"
                    ("Id", "TenantId", "Name", "NormalizedName", "IsActive", "IsDefault", "HasBeenUsed",
                     "Rank", "BadgeColor", "LegacyLevel", "ExtraProperties", "ConcurrencyStamp", "CreationTime")
                SELECT md5(t."Id"::text || ':communication-priority:' || levels.level::text)::uuid,
                    t."Id", levels.name, upper(levels.name), TRUE, levels.level = 0,
                    EXISTS (SELECT 1 FROM "CommunicationCampaigns" c
                        WHERE c."TenantId" = t."Id" AND c."ImportanceLevel" = levels.level)
                    OR EXISTS (SELECT 1 FROM "CommunicationApprovalRules" r
                        WHERE r."TenantId" = t."Id" AND r."ImportanceLevel" = levels.level),
                    levels.rank, levels.color, levels.level, '{}',
                    md5(t."Id"::text || ':priority-stamp:' || levels.level::text), now()
                FROM "AbpTenants" t
                CROSS JOIN (VALUES (0, 'Normal', 10, 'neutral'), (1, 'Urgent', 20, 'amber'),
                    (2, 'Critical', 30, 'red')) levels(level, name, rank, color)
                WHERE NOT t."IsDeleted";

                UPDATE "CommunicationCampaigns" c
                SET "AcademicYearId" = b."AcademicYearId"
                FROM "academic_EducationMediums" m
                JOIN "academic_EducationBoards" b ON b."Id" = m."EducationBoardId"
                    AND b."TenantId" = m."TenantId"
                WHERE c."AcademicYearId" IS NULL AND c."AcademicMediumId" = m."Id"
                    AND c."TenantId" = m."TenantId";

                UPDATE "CommunicationCampaigns" c SET "PriorityId" = p."Id"
                FROM "CommunicationPriorities" p
                WHERE c."TenantId" = p."TenantId" AND c."ImportanceLevel" = p."LegacyLevel";

                UPDATE "CommunicationApprovalRules" r SET "PriorityId" = p."Id"
                FROM "CommunicationPriorities" p
                WHERE r."TenantId" = p."TenantId" AND r."ImportanceLevel" = p."LegacyLevel";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_CommunicationCampaigns_PriorityId",
                table: "CommunicationCampaigns",
                column: "PriorityId");

            migrationBuilder.CreateIndex(
                name: "IX_CommunicationApprovalRules_PriorityId",
                table: "CommunicationApprovalRules",
                column: "PriorityId");

            migrationBuilder.CreateIndex(
                name: "UX_HolidayType_Default",
                table: "AppHolidayTypes",
                columns: new[] { "TenantId", "IsDefault" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE AND \"IsActive\" = TRUE AND \"IsDefault\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "UX_HolidayType_Name",
                table: "AppHolidayTypes",
                columns: new[] { "TenantId", "NormalizedName" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE");

            migrationBuilder.CreateIndex(
                name: "UX_EventType_Default",
                table: "AppEventTypes",
                columns: new[] { "TenantId", "IsDefault" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE AND \"IsActive\" = TRUE AND \"IsDefault\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "UX_EventType_Name",
                table: "AppEventTypes",
                columns: new[] { "TenantId", "NormalizedName" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE");

            migrationBuilder.CreateIndex(
                name: "UX_AnnouncementType_Default",
                table: "AnnouncementTypes",
                columns: new[] { "TenantId", "IsDefault" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE AND \"AcademicMediumId\" IS NULL AND \"IsActive\" = TRUE AND \"IsDefault\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "UX_AnnouncementType_Name",
                table: "AnnouncementTypes",
                columns: new[] { "TenantId", "NormalizedName" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE AND \"AcademicMediumId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CommunicationPriorities_TenantId_LegacyLevel",
                table: "CommunicationPriorities",
                columns: new[] { "TenantId", "LegacyLevel" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE AND \"LegacyLevel\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_CommunicationPriority_Default",
                table: "CommunicationPriorities",
                columns: new[] { "TenantId", "IsDefault" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE AND \"IsActive\" = TRUE AND \"IsDefault\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "UX_CommunicationPriority_Name",
                table: "CommunicationPriorities",
                columns: new[] { "TenantId", "NormalizedName" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE");

            migrationBuilder.CreateIndex(
                name: "UX_CommunicationPriority_Rank",
                table: "CommunicationPriorities",
                columns: new[] { "TenantId", "Rank" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE AND \"IsActive\" = TRUE");

            migrationBuilder.AddForeignKey(
                name: "FK_CommunicationApprovalRules_CommunicationPriorities_Priority~",
                table: "CommunicationApprovalRules",
                column: "PriorityId",
                principalTable: "CommunicationPriorities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CommunicationCampaigns_CommunicationPriorities_PriorityId",
                table: "CommunicationCampaigns",
                column: "PriorityId",
                principalTable: "CommunicationPriorities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CommunicationApprovalRules_CommunicationPriorities_Priority~",
                table: "CommunicationApprovalRules");

            migrationBuilder.DropForeignKey(
                name: "FK_CommunicationCampaigns_CommunicationPriorities_PriorityId",
                table: "CommunicationCampaigns");

            migrationBuilder.DropTable(
                name: "CommunicationPriorities");

            migrationBuilder.DropIndex(
                name: "IX_CommunicationCampaigns_PriorityId",
                table: "CommunicationCampaigns");

            migrationBuilder.DropIndex(
                name: "IX_CommunicationApprovalRules_PriorityId",
                table: "CommunicationApprovalRules");

            migrationBuilder.DropIndex(
                name: "UX_HolidayType_Default",
                table: "AppHolidayTypes");

            migrationBuilder.DropIndex(
                name: "UX_HolidayType_Name",
                table: "AppHolidayTypes");

            migrationBuilder.DropIndex(
                name: "UX_EventType_Default",
                table: "AppEventTypes");

            migrationBuilder.DropIndex(
                name: "UX_EventType_Name",
                table: "AppEventTypes");

            migrationBuilder.DropIndex(
                name: "UX_AnnouncementType_Default",
                table: "AnnouncementTypes");

            migrationBuilder.DropIndex(
                name: "UX_AnnouncementType_Name",
                table: "AnnouncementTypes");

            migrationBuilder.DropColumn(
                name: "PriorityId",
                table: "CommunicationCampaigns");

            migrationBuilder.DropColumn(
                name: "PriorityId",
                table: "CommunicationApprovalRules");

            migrationBuilder.DropColumn(
                name: "HasBeenUsed",
                table: "AppHolidayTypes");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "AppHolidayTypes");

            migrationBuilder.DropColumn(
                name: "IsDefault",
                table: "AppHolidayTypes");

            migrationBuilder.DropColumn(
                name: "NormalizedName",
                table: "AppHolidayTypes");

            migrationBuilder.DropColumn(
                name: "HasBeenUsed",
                table: "AppEventTypes");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "AppEventTypes");

            migrationBuilder.DropColumn(
                name: "IsDefault",
                table: "AppEventTypes");

            migrationBuilder.DropColumn(
                name: "IsMeeting",
                table: "AppEventTypes");

            migrationBuilder.DropColumn(
                name: "NormalizedName",
                table: "AppEventTypes");

            migrationBuilder.DropColumn(
                name: "HasBeenUsed",
                table: "AnnouncementTypes");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "AnnouncementTypes");

            migrationBuilder.DropColumn(
                name: "IsDefault",
                table: "AnnouncementTypes");

            migrationBuilder.DropColumn(
                name: "NormalizedName",
                table: "AnnouncementTypes");
        }
    }
}
