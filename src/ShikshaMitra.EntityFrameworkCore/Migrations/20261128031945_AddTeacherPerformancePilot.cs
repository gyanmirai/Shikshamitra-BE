using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddTeacherPerformancePilot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppTeacherPilotCohorts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    StartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    EndsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    CpdStartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    CpdEndsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    GoalPrompt = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    GujaratiPrompt = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    WorksheetReference = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    WorksheetOfficerUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppTeacherPilotCohorts", x => x.Id);
                    table.UniqueConstraint("AK_AppTeacherPilotCohorts_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "AppTeacherPilotCommandReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ResourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    AppliedRevision = table.Column<int>(type: "integer", nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppTeacherPilotCommandReceipts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AppTeacherPilotMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CohortId = table.Column<Guid>(type: "uuid", nullable: false),
                    TeacherEmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    MentorEmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    MentorRevision = table.Column<int>(type: "integer", nullable: false),
                    CohortRevision = table.Column<int>(type: "integer", nullable: false),
                    GoalPrompt = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    GujaratiPrompt = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Closed = table.Column<bool>(type: "boolean", nullable: false),
                    AssignmentReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppTeacherPilotMembers", x => x.Id);
                    table.UniqueConstraint("AK_AppTeacherPilotMembers_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_AppTeacherPilotMembers_AppTeacherPilotCohorts_TenantId_Coho~",
                        columns: x => new { x.TenantId, x.CohortId },
                        principalTable: "AppTeacherPilotCohorts",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AppTeacherCpdClaims",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    Activity = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Provider = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    SessionReference = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    SessionKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CompletedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Mode = table.Column<int>(type: "integer", nullable: false),
                    ClaimedAttendanceMinutes = table.Column<int>(type: "integer", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    CurrentDecisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppTeacherCpdClaims", x => x.Id);
                    table.UniqueConstraint("AK_AppTeacherCpdClaims_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_AppTeacherCpdClaims_AppTeacherPilotMembers_TenantId_MemberId",
                        columns: x => new { x.TenantId, x.MemberId },
                        principalTable: "AppTeacherPilotMembers",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AppTeacherGrowthPlans",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Goal = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Action = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Support = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    DueOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ObservationContext = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Strength = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    NextAction = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    FollowUpDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ObservationMentorRevision = table.Column<int>(type: "integer", nullable: false),
                    ObservationShared = table.Column<bool>(type: "boolean", nullable: false),
                    TeacherContext = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Handover = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    HandoverMentorRevision = table.Column<int>(type: "integer", nullable: false),
                    FollowedUpOn = table.Column<DateOnly>(type: "date", nullable: true),
                    FollowUp = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    FollowUpMentorRevision = table.Column<int>(type: "integer", nullable: false),
                    ClosureReason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppTeacherGrowthPlans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppTeacherGrowthPlans_AppTeacherPilotMembers_TenantId_Membe~",
                        columns: x => new { x.TenantId, x.MemberId },
                        principalTable: "AppTeacherPilotMembers",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AppTeacherCpdVerifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ClaimId = table.Column<Guid>(type: "uuid", nullable: false),
                    SupersedesId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Decision = table.Column<int>(type: "integer", nullable: false),
                    VerifiedAttendanceMinutes = table.Column<int>(type: "integer", nullable: true),
                    CreditedMinutes = table.Column<int>(type: "integer", nullable: false),
                    Channel = table.Column<int>(type: "integer", nullable: true),
                    Domain = table.Column<int>(type: "integer", nullable: true),
                    ProfileReference = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    EvidenceReference = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppTeacherCpdVerifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppTeacherCpdVerifications_AppTeacherCpdClaims_TenantId_Cla~",
                        columns: x => new { x.TenantId, x.ClaimId },
                        principalTable: "AppTeacherCpdClaims",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherCpdClaims_TenantId_MemberId_SessionKey",
                table: "AppTeacherCpdClaims",
                columns: new[] { "TenantId", "MemberId", "SessionKey" },
                unique: true,
                filter: "\"Status\" = 4");

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherCpdClaims_TenantId_MemberId_Status_CompletedOn",
                table: "AppTeacherCpdClaims",
                columns: new[] { "TenantId", "MemberId", "Status", "CompletedOn" });

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherCpdVerifications_TenantId_ClaimId_Revision",
                table: "AppTeacherCpdVerifications",
                columns: new[] { "TenantId", "ClaimId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherGrowthPlans_TenantId_MemberId",
                table: "AppTeacherGrowthPlans",
                columns: new[] { "TenantId", "MemberId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherPilotCohorts_TenantId",
                table: "AppTeacherPilotCohorts",
                column: "TenantId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherPilotCommandReceipts_TenantId_ActorId_RequestId",
                table: "AppTeacherPilotCommandReceipts",
                columns: new[] { "TenantId", "ActorId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherPilotMembers_TenantId_CohortId_MentorEmployeeId",
                table: "AppTeacherPilotMembers",
                columns: new[] { "TenantId", "CohortId", "MentorEmployeeId" });

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherPilotMembers_TenantId_CohortId_TeacherEmployeeId",
                table: "AppTeacherPilotMembers",
                columns: new[] { "TenantId", "CohortId", "TeacherEmployeeId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppTeacherCpdVerifications");

            migrationBuilder.DropTable(
                name: "AppTeacherGrowthPlans");

            migrationBuilder.DropTable(
                name: "AppTeacherPilotCommandReceipts");

            migrationBuilder.DropTable(
                name: "AppTeacherCpdClaims");

            migrationBuilder.DropTable(
                name: "AppTeacherPilotMembers");

            migrationBuilder.DropTable(
                name: "AppTeacherPilotCohorts");
        }
    }
}
