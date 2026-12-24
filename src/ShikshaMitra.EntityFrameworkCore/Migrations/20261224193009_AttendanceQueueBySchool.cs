using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AttendanceQueueBySchool : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AppNotificationInfos_DueAt_TenantId_Id",
                table: "AppNotificationInfos");

            migrationBuilder.CreateIndex(
                name: "IX_AppNotificationInfos_TenantId_DueAt_Id",
                table: "AppNotificationInfos",
                columns: new[] { "TenantId", "DueAt", "Id" },
                filter: "\"DueAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_HR_AttendanceMail_History",
                table: "AppNotificationInfos",
                columns: new[] { "TenantId", "DeliveryStatus", "NotificationTime", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AppNotificationInfos_TenantId_DueAt_Id",
                table: "AppNotificationInfos");

            migrationBuilder.DropIndex(
                name: "IX_HR_AttendanceMail_History",
                table: "AppNotificationInfos");

            migrationBuilder.CreateIndex(
                name: "IX_AppNotificationInfos_DueAt_TenantId_Id",
                table: "AppNotificationInfos",
                columns: new[] { "DueAt", "TenantId", "Id" },
                filter: "\"DueAt\" IS NOT NULL");
        }
    }
}
