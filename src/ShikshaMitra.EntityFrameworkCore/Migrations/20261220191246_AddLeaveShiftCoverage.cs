using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddLeaveShiftCoverage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeOnly>(
                name: "ApprovedExpectedWorkEnd",
                table: "AppEmployeeLeaves",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "ApprovedExpectedWorkStart",
                table: "AppEmployeeLeaves",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "ApprovedLeaveEnd",
                table: "AppEmployeeLeaves",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "ApprovedLeaveStart",
                table: "AppEmployeeLeaves",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovedSchoolTimeZoneId",
                table: "AppEmployeeLeaves",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedShiftAssignmentId",
                table: "AppEmployeeLeaves",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ShiftHalf",
                table: "AppEmployeeLeaves",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ApprovedExpectedWorkEnd",
                table: "AppEmployeeLeaves");

            migrationBuilder.DropColumn(
                name: "ApprovedExpectedWorkStart",
                table: "AppEmployeeLeaves");

            migrationBuilder.DropColumn(
                name: "ApprovedLeaveEnd",
                table: "AppEmployeeLeaves");

            migrationBuilder.DropColumn(
                name: "ApprovedLeaveStart",
                table: "AppEmployeeLeaves");

            migrationBuilder.DropColumn(
                name: "ApprovedSchoolTimeZoneId",
                table: "AppEmployeeLeaves");

            migrationBuilder.DropColumn(
                name: "ApprovedShiftAssignmentId",
                table: "AppEmployeeLeaves");

            migrationBuilder.DropColumn(
                name: "ShiftHalf",
                table: "AppEmployeeLeaves");
        }
    }
}
