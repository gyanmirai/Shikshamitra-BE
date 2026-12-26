using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddPayslipAmountCorrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PayrollBankAccountId",
                table: "HR_SalarySlips",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PayrollExpenseId",
                table: "HR_SalarySlips",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AdjustmentsJson",
                table: "HR_PayslipCorrections",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PayrollBankAccountId",
                table: "HR_SalarySlips");

            migrationBuilder.DropColumn(
                name: "PayrollExpenseId",
                table: "HR_SalarySlips");

            migrationBuilder.DropColumn(
                name: "AdjustmentsJson",
                table: "HR_PayslipCorrections");
        }
    }
}
