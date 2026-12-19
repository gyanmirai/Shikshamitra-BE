using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261219150000_AddTransportAttendanceCrew")]
public class AddTransportAttendanceCrew : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		// Today's schedule cannot establish who was assigned to an earlier run.
		migrationBuilder.AddColumn<Guid>("DriverUserId", "AppTransportAttendanceRuns", type: "uuid", nullable: true);
		migrationBuilder.AddColumn<Guid>("ConductorUserId", "AppTransportAttendanceRuns", type: "uuid", nullable: true);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropColumn("DriverUserId", "AppTransportAttendanceRuns");
		migrationBuilder.DropColumn("ConductorUserId", "AppTransportAttendanceRuns");
	}
}
