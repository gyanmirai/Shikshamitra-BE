using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations;

public partial class AddLeaveApprovalAndPayrollAdjustmentEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "EarningComponentId",
            table: "HR_PayrollAdjustments",
            type: "uuid",
            nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "ApprovalRemarks",
            table: "AppEmployeeLeaves",
            type: "character varying(2000)",
            maxLength: 2000,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "EarningComponentId", table: "HR_PayrollAdjustments");
        migrationBuilder.DropColumn(name: "ApprovalRemarks", table: "AppEmployeeLeaves");
    }
}
