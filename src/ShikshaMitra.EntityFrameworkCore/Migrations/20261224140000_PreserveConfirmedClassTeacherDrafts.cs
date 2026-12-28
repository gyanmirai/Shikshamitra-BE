using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261224140000_PreserveConfirmedClassTeacherDrafts")]
public class PreserveConfirmedClassTeacherDrafts : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<Guid>(name: "DraftTeacherId", table: "academic_ClassTeachers", type: "uuid", nullable: true);
		migrationBuilder.AddColumn<bool>(name: "HasDraftChange", table: "academic_ClassTeachers", type: "boolean", nullable: false, defaultValue: false);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropColumn(name: "DraftTeacherId", table: "academic_ClassTeachers");
		migrationBuilder.DropColumn(name: "HasDraftChange", table: "academic_ClassTeachers");
	}
}
