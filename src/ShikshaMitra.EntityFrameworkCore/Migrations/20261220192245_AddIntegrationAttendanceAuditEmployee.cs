using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddIntegrationAttendanceAuditEmployee : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AcceptedEmployeeId",
                table: "HR_AttendanceImportRows",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_HR_AttendanceImportRows_Tenant_Batch_AcceptedEmployee",
                table: "HR_AttendanceImportRows",
                columns: new[] { "TenantId", "BatchId", "AcceptedEmployeeId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_HR_AttendanceImportRows_Tenant_Batch_AcceptedEmployee",
                table: "HR_AttendanceImportRows");

            migrationBuilder.DropColumn(
                name: "AcceptedEmployeeId",
                table: "HR_AttendanceImportRows");
        }
    }
}
