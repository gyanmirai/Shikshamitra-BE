using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddAttendanceSchoolClockEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeOnly>(
                name: "AcceptedExpectedWorkEnd",
                table: "AppEmployeeAttendances",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "AcceptedExpectedWorkStart",
                table: "AppEmployeeAttendances",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AcceptedHalfDayCaptureMode",
                table: "AppEmployeeAttendances",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AcceptedHalfDayLeaveId",
                table: "AppEmployeeAttendances",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AcceptedHalfDayOutcome",
                table: "AppEmployeeAttendances",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcceptedSchoolTimeZoneId",
                table: "AppEmployeeAttendances",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CanonicalPunchAdopted",
                table: "AppEmployeeAttendances",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ResolvedPunchInUtc",
                table: "AppEmployeeAttendances",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ResolvedPunchOutUtc",
                table: "AppEmployeeAttendances",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "SchoolLocalTimeIn",
                table: "AppEmployeeAttendances",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "SchoolLocalTimeOut",
                table: "AppEmployeeAttendances",
                type: "time without time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AcceptedExpectedWorkEnd",
                table: "AppEmployeeAttendances");

            migrationBuilder.DropColumn(
                name: "AcceptedExpectedWorkStart",
                table: "AppEmployeeAttendances");

            migrationBuilder.DropColumn(
                name: "AcceptedHalfDayCaptureMode",
                table: "AppEmployeeAttendances");

            migrationBuilder.DropColumn(
                name: "AcceptedHalfDayLeaveId",
                table: "AppEmployeeAttendances");

            migrationBuilder.DropColumn(
                name: "AcceptedHalfDayOutcome",
                table: "AppEmployeeAttendances");

            migrationBuilder.DropColumn(
                name: "AcceptedSchoolTimeZoneId",
                table: "AppEmployeeAttendances");

            migrationBuilder.DropColumn(
                name: "CanonicalPunchAdopted",
                table: "AppEmployeeAttendances");

            migrationBuilder.DropColumn(
                name: "ResolvedPunchInUtc",
                table: "AppEmployeeAttendances");

            migrationBuilder.DropColumn(
                name: "ResolvedPunchOutUtc",
                table: "AppEmployeeAttendances");

            migrationBuilder.DropColumn(
                name: "SchoolLocalTimeIn",
                table: "AppEmployeeAttendances");

            migrationBuilder.DropColumn(
                name: "SchoolLocalTimeOut",
                table: "AppEmployeeAttendances");
        }
    }
}
