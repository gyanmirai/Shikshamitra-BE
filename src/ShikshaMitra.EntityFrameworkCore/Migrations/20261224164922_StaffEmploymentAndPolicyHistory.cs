using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class StaffEmploymentAndPolicyHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Employees_TenantId_AdharLookup_Unique",
                table: "AppEmployees");

            migrationBuilder.DropIndex(
                name: "IX_Employees_TenantId_PanLookup_Unique",
                table: "AppEmployees");

            migrationBuilder.AddColumn<bool>(
                name: "AwaitingRehireApproval",
                table: "AppEmployees",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "HasSubsequentEmployment",
                table: "AppEmployees",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "PreviousEmploymentId",
                table: "AppEmployees",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "HR_PolicyGroupChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    WasMember = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HR_PolicyGroupChanges", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppEmployees_PreviousEmploymentId",
                table: "AppEmployees",
                column: "PreviousEmploymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantId_AdharLookup_Unique",
                table: "AppEmployees",
                columns: new[] { "TenantId", "AdharLookup" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"HasSubsequentEmployment\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantId_PanLookup_Unique",
                table: "AppEmployees",
                columns: new[] { "TenantId", "PanLookup" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"HasSubsequentEmployment\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_HR_PolicyGroupChanges_Group",
                table: "HR_PolicyGroupChanges",
                columns: new[] { "TenantId", "AcademicYearId", "GroupId", "EffectiveFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_HR_PolicyGroupChanges_Staff",
                table: "HR_PolicyGroupChanges",
                columns: new[] { "TenantId", "AcademicYearId", "EmployeeId", "EffectiveFrom", "GroupId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_AppEmployees_AppEmployees_PreviousEmploymentId",
                table: "AppEmployees",
                column: "PreviousEmploymentId",
                principalTable: "AppEmployees",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AppEmployees_AppEmployees_PreviousEmploymentId",
                table: "AppEmployees");

            migrationBuilder.DropTable(
                name: "HR_PolicyGroupChanges");

            migrationBuilder.DropIndex(
                name: "IX_AppEmployees_PreviousEmploymentId",
                table: "AppEmployees");

            migrationBuilder.DropIndex(
                name: "IX_Employees_TenantId_AdharLookup_Unique",
                table: "AppEmployees");

            migrationBuilder.DropIndex(
                name: "IX_Employees_TenantId_PanLookup_Unique",
                table: "AppEmployees");

            migrationBuilder.DropColumn(
                name: "AwaitingRehireApproval",
                table: "AppEmployees");

            migrationBuilder.DropColumn(
                name: "HasSubsequentEmployment",
                table: "AppEmployees");

            migrationBuilder.DropColumn(
                name: "PreviousEmploymentId",
                table: "AppEmployees");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantId_AdharLookup_Unique",
                table: "AppEmployees",
                columns: new[] { "TenantId", "AdharLookup" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantId_PanLookup_Unique",
                table: "AppEmployees",
                columns: new[] { "TenantId", "PanLookup" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }
    }
}
