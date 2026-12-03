using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class SchoolCpdWorkspace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "MemberId",
                table: "AppTeacherCpdClaims",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "ClassificationReference",
                table: "AppTeacherCpdClaims",
                type: "character varying(160)",
                maxLength: 160,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "DutyNominee",
                table: "AppTeacherCpdClaims",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "EmployeeId",
                table: "AppTeacherCpdClaims",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PeriodId",
                table: "AppTeacherCpdClaims",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RecordedBy",
                table: "AppTeacherCpdClaims",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RosterEvidenceCoversAttendee",
                table: "AppTeacherCpdClaims",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "SessionId",
                table: "AppTeacherCpdClaims",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "SubjectSpecific",
                table: "AppTeacherCpdClaims",
                type: "boolean",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AppSchoolCpdPeriods",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
                    BoardId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsCbse = table.Column<bool>(type: "boolean", nullable: false),
                    StartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    EndsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    PolicyReference = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    AcceptSignedRoster = table.Column<bool>(type: "boolean", nullable: false),
                    AllowOwnClaims = table.Column<bool>(type: "boolean", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppSchoolCpdPeriods", x => x.Id);
                    table.UniqueConstraint("AK_AppSchoolCpdPeriods_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "AppSchoolCpdSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EvidenceReference = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    RecordedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NominationReference = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    DutyStartsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DutyEndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RosterOutcomeJson = table.Column<string>(type: "text", nullable: false),
                    SchoolRun = table.Column<bool>(type: "boolean", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppSchoolCpdSessions", x => x.Id);
                    table.UniqueConstraint("AK_AppSchoolCpdSessions_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "AppSchoolCpdParticipants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    EndsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    RecordedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppSchoolCpdParticipants", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppSchoolCpdParticipants_AppSchoolCpdPeriods_TenantId_Perio~",
                        columns: x => new { x.TenantId, x.PeriodId },
                        principalTable: "AppSchoolCpdPeriods",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            BackfillLegacyCpdEmployeeIdentity(migrationBuilder);

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherCpdClaims_TenantId_EmployeeId_SessionKey",
                table: "AppTeacherCpdClaims",
                columns: new[] { "TenantId", "EmployeeId", "SessionKey" },
                unique: true,
                filter: "\"Status\" = 4 AND \"EmployeeId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherCpdClaims_TenantId_PeriodId_CompletedOn",
                table: "AppTeacherCpdClaims",
                columns: new[] { "TenantId", "PeriodId", "CompletedOn" });

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherCpdClaims_TenantId_SessionId",
                table: "AppTeacherCpdClaims",
                columns: new[] { "TenantId", "SessionId" });

            migrationBuilder.CreateIndex(
                name: "IX_AppSchoolCpdParticipants_TenantId_PeriodId_EmployeeId_Start~",
                table: "AppSchoolCpdParticipants",
                columns: new[] { "TenantId", "PeriodId", "EmployeeId", "StartsOn" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppSchoolCpdPeriods_TenantId_BoardId_StartsOn",
                table: "AppSchoolCpdPeriods",
                columns: new[] { "TenantId", "BoardId", "StartsOn" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_AppTeacherCpdClaims_AppSchoolCpdPeriods_TenantId_PeriodId",
                table: "AppTeacherCpdClaims",
                columns: new[] { "TenantId", "PeriodId" },
                principalTable: "AppSchoolCpdPeriods",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_AppTeacherCpdClaims_AppSchoolCpdSessions_TenantId_SessionId",
                table: "AppTeacherCpdClaims",
                columns: new[] { "TenantId", "SessionId" },
                principalTable: "AppSchoolCpdSessions",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            RemoveLegacyCpdEmployeeIdentityFence(migrationBuilder);

            migrationBuilder.DropForeignKey(
                name: "FK_AppTeacherCpdClaims_AppSchoolCpdPeriods_TenantId_PeriodId",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropForeignKey(
                name: "FK_AppTeacherCpdClaims_AppSchoolCpdSessions_TenantId_SessionId",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropTable(
                name: "AppSchoolCpdParticipants");

            migrationBuilder.DropTable(
                name: "AppSchoolCpdSessions");

            migrationBuilder.DropTable(
                name: "AppSchoolCpdPeriods");

            migrationBuilder.DropIndex(
                name: "IX_AppTeacherCpdClaims_TenantId_EmployeeId_SessionKey",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropIndex(
                name: "IX_AppTeacherCpdClaims_TenantId_PeriodId_CompletedOn",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropIndex(
                name: "IX_AppTeacherCpdClaims_TenantId_SessionId",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropColumn(
                name: "ClassificationReference",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropColumn(
                name: "DutyNominee",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropColumn(
                name: "EmployeeId",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropColumn(
                name: "PeriodId",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropColumn(
                name: "RecordedBy",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropColumn(
                name: "RosterEvidenceCoversAttendee",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropColumn(
                name: "SessionId",
                table: "AppTeacherCpdClaims");

            migrationBuilder.DropColumn(
                name: "SubjectSpecific",
                table: "AppTeacherCpdClaims");

            migrationBuilder.AlterColumn<Guid>(
                name: "MemberId",
                table: "AppTeacherCpdClaims",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
