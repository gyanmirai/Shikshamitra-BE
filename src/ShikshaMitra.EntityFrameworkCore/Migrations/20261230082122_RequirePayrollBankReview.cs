using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class RequirePayrollBankReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BankReviewVersion",
                table: "AppEmployeePayrollDetails",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendingBankChange",
                table: "AppEmployeePayrollDetails",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BankReviewVersion",
                table: "AppEmployeePayrollDetails");

            migrationBuilder.DropColumn(
                name: "PendingBankChange",
                table: "AppEmployeePayrollDetails");
        }
    }
}
