using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AttendanceDeliveryAndAppraisalMetrics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "TimeOut",
                table: "HR_AttendanceImportRows",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "TimeIn",
                table: "HR_AttendanceImportRows",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32,
                oldNullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "CompetencyScores",
                table: "AppStaffAppraisals",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HasImprovementPlan",
                table: "AppStaffAppraisals",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Attempts",
                table: "AppNotificationInfos",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateOnly>(
                name: "AttendanceDate",
                table: "AppNotificationInfos",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeliveryStatus",
                table: "AppNotificationInfos",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "DueAt",
                table: "AppNotificationInfos",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EmployeeId",
                table: "AppNotificationInfos",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RuleId",
                table: "AppNotificationInfos",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "HR_AttendanceDeviceEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmittedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    IntegrationProvider = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ExternalEventId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    AttendanceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    SchoolTimeZone = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Direction = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    Status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    ErrorCode = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    PairedOccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ProcessedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ProcessedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraProperties = table.Column<string>(type: "text", nullable: false),
                    ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatorId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HR_AttendanceDeviceEvents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppNotificationInfos_DueAt_TenantId_Id",
                table: "AppNotificationInfos",
                columns: new[] { "DueAt", "TenantId", "Id" },
                filter: "\"DueAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AppNotificationInfos_TenantId_NotificationTime_Id",
                table: "AppNotificationInfos",
                columns: new[] { "TenantId", "NotificationTime", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_HR_AttendanceMail_Once",
                table: "AppNotificationInfos",
                columns: new[] { "TenantId", "EmployeeId", "AttendanceDate", "NotificationType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HR_AttendanceMail_Status",
                table: "AppAutomatedNotificationsSettings",
                columns: new[] { "TenantId", "EmployeeAttendanceStatusType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HR_DeviceEvents_Created",
                table: "HR_AttendanceDeviceEvents",
                columns: new[] { "TenantId", "CreationTime", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_HR_DeviceEvents_Reference",
                table: "HR_AttendanceDeviceEvents",
                columns: new[] { "TenantId", "IntegrationProvider", "ExternalEventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HR_DeviceEvents_StaffDate",
                table: "HR_AttendanceDeviceEvents",
                columns: new[] { "TenantId", "EmployeeId", "AttendanceDate" });

            migrationBuilder.CreateIndex(
                name: "IX_HR_DeviceEvents_Status",
                table: "HR_AttendanceDeviceEvents",
                columns: new[] { "TenantId", "Status", "CreationTime", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HR_AttendanceDeviceEvents");

            migrationBuilder.DropIndex(
                name: "IX_AppNotificationInfos_DueAt_TenantId_Id",
                table: "AppNotificationInfos");

            migrationBuilder.DropIndex(
                name: "IX_AppNotificationInfos_TenantId_NotificationTime_Id",
                table: "AppNotificationInfos");

            migrationBuilder.DropIndex(
                name: "IX_HR_AttendanceMail_Once",
                table: "AppNotificationInfos");

            migrationBuilder.DropIndex(
                name: "IX_HR_AttendanceMail_Status",
                table: "AppAutomatedNotificationsSettings");

            migrationBuilder.DropColumn(
                name: "CompetencyScores",
                table: "AppStaffAppraisals");

            migrationBuilder.DropColumn(
                name: "HasImprovementPlan",
                table: "AppStaffAppraisals");

            migrationBuilder.DropColumn(
                name: "Attempts",
                table: "AppNotificationInfos");

            migrationBuilder.DropColumn(
                name: "AttendanceDate",
                table: "AppNotificationInfos");

            migrationBuilder.DropColumn(
                name: "DeliveryStatus",
                table: "AppNotificationInfos");

            migrationBuilder.DropColumn(
                name: "DueAt",
                table: "AppNotificationInfos");

            migrationBuilder.DropColumn(
                name: "EmployeeId",
                table: "AppNotificationInfos");

            migrationBuilder.DropColumn(
                name: "RuleId",
                table: "AppNotificationInfos");

            migrationBuilder.AlterColumn<string>(
                name: "TimeOut",
                table: "HR_AttendanceImportRows",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(40)",
                oldMaxLength: 40,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "TimeIn",
                table: "HR_AttendanceImportRows",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(40)",
                oldMaxLength: 40,
                oldNullable: true);
        }
    }
}
