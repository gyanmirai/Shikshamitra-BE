using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class CompletePerformanceManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AppTeacherPilotCohorts_TenantId",
                table: "AppTeacherPilotCohorts");

            migrationBuilder.AlterColumn<Guid>(
                name: "MentorEmployeeId",
                table: "AppTeacherPilotMembers",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<int>(
                name: "ApprovalLevels",
                table: "AppStaffAppraisals",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<Guid[]>(
                name: "ApproverUserIds",
                table: "AppStaffAppraisals",
                type: "uuid[]",
                nullable: false,
                defaultValue: new Guid[0]);

            migrationBuilder.AddColumn<Guid[]>(
                name: "ContributorUserIds",
                table: "AppStaffAppraisals",
                type: "uuid[]",
                nullable: false,
                defaultValue: new Guid[0]);

            migrationBuilder.AddColumn<DateOnly>(
                name: "NextFollowUp",
                table: "AppStaffAppraisals",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "PendingContributorKeys",
                table: "AppStaffAppraisals",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.AddColumn<string>(
                name: "WorkflowJson",
                table: "AppStaffAppraisals",
                type: "text",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.CreateTable(
                name: "AppAppraisalRubrics",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    NameKey = table.Column<string>(type: "text", nullable: false),
                    CriteriaJson = table.Column<string>(type: "text", nullable: false),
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
                    table.PrimaryKey("PK_AppAppraisalRubrics", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherPilotCohorts_TenantId_AcademicYearId",
                table: "AppTeacherPilotCohorts",
                columns: new[] { "TenantId", "AcademicYearId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppAppraisalRubrics_TenantId_NameKey",
                table: "AppAppraisalRubrics",
                columns: new[] { "TenantId", "NameKey" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppAppraisalRubrics");

            migrationBuilder.DropIndex(
                name: "IX_AppTeacherPilotCohorts_TenantId_AcademicYearId",
                table: "AppTeacherPilotCohorts");

            migrationBuilder.DropColumn(
                name: "ApprovalLevels",
                table: "AppStaffAppraisals");

            migrationBuilder.DropColumn(
                name: "ApproverUserIds",
                table: "AppStaffAppraisals");

            migrationBuilder.DropColumn(
                name: "ContributorUserIds",
                table: "AppStaffAppraisals");

            migrationBuilder.DropColumn(
                name: "NextFollowUp",
                table: "AppStaffAppraisals");

            migrationBuilder.DropColumn(
                name: "PendingContributorKeys",
                table: "AppStaffAppraisals");

            migrationBuilder.DropColumn(
                name: "WorkflowJson",
                table: "AppStaffAppraisals");

            migrationBuilder.AlterColumn<Guid>(
                name: "MentorEmployeeId",
                table: "AppTeacherPilotMembers",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppTeacherPilotCohorts_TenantId",
                table: "AppTeacherPilotCohorts",
                column: "TenantId",
                unique: true);
        }
    }
}
