using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261211180000_AddEmployeeLeaveHalfDaySession")]
public class AddEmployeeLeaveHalfDaySession : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder) =>
		migrationBuilder.AddColumn<int>("HalfDaySession", "AppEmployeeLeaves", type: "integer", nullable: true);

	protected override void Down(MigrationBuilder migrationBuilder) =>
		migrationBuilder.DropColumn("HalfDaySession", "AppEmployeeLeaves");
}
