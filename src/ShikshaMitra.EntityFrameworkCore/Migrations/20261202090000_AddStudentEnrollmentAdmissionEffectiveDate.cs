using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261202090000_AddStudentEnrollmentAdmissionEffectiveDate")]
public class AddStudentEnrollmentAdmissionEffectiveDate : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder) =>
		migrationBuilder.AddColumn<DateTime>(
			name: "AdmissionEffectiveDate",
			table: "AppStudentEnrollments",
			type: "date",
			nullable: true);

	protected override void Down(MigrationBuilder migrationBuilder) =>
		migrationBuilder.DropColumn(name: "AdmissionEffectiveDate", table: "AppStudentEnrollments");
}
