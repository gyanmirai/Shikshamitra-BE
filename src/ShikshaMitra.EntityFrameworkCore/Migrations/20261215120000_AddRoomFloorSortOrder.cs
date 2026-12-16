using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261215120000_AddRoomFloorSortOrder")]
public class AddRoomFloorSortOrder : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder) =>
		migrationBuilder.AddColumn<int>("FloorSortOrder", "academic_Rooms", type: "integer", nullable: true);

	protected override void Down(MigrationBuilder migrationBuilder) =>
		migrationBuilder.DropColumn("FloorSortOrder", "academic_Rooms");
}
