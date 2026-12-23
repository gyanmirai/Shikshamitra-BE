using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AllowReaddingEmployeeFamilyContacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_EmployeeFamilyMembers_EmployeeId_RelationType_Unique",
                table: "AppEmployeeFamilyMembers");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeFamilyMembers_EmployeeId_RelationType_Unique",
                table: "AppEmployeeFamilyMembers",
                columns: new[] { "EmployeeId", "RelationType" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_EmployeeFamilyMembers_EmployeeId_RelationType_Unique",
                table: "AppEmployeeFamilyMembers");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeFamilyMembers_EmployeeId_RelationType_Unique",
                table: "AppEmployeeFamilyMembers",
                columns: new[] { "EmployeeId", "RelationType" },
                unique: true);
        }
    }
}
