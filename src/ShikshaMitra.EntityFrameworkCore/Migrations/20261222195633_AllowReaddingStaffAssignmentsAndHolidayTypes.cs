using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AllowReaddingStaffAssignmentsAndHolidayTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AppHolidayTypes_Name_TenantId",
                table: "AppHolidayTypes");

            migrationBuilder.DropIndex(
                name: "IX_EmployeeOrganizationAssignments_Tenant_Employee_Stage_Unique",
                table: "AppEmployeeOrganizationAssignments");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeOrganizationAssignments_Tenant_Employee_Stage_Unique",
                table: "AppEmployeeOrganizationAssignments",
                columns: new[] { "TenantId", "EmployeeId", "EducationMediumStageId" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_EmployeeOrganizationAssignments_Tenant_Employee_Stage_Unique",
                table: "AppEmployeeOrganizationAssignments");

            migrationBuilder.CreateIndex(
                name: "IX_AppHolidayTypes_Name_TenantId",
                table: "AppHolidayTypes",
                columns: new[] { "Name", "TenantId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeOrganizationAssignments_Tenant_Employee_Stage_Unique",
                table: "AppEmployeeOrganizationAssignments",
                columns: new[] { "TenantId", "EmployeeId", "EducationMediumStageId" },
                unique: true);
        }
    }
}
