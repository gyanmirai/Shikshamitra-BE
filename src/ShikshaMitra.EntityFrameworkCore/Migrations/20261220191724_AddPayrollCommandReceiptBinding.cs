using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddPayrollCommandReceiptBinding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BindingJson",
                table: "HR_PayrollCommandReceipts",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BindingVersion",
                table: "HR_PayrollCommandReceipts",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BindingJson",
                table: "HR_PayrollCommandReceipts");

            migrationBuilder.DropColumn(
                name: "BindingVersion",
                table: "HR_PayrollCommandReceipts");
        }
    }
}
