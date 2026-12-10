using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261210120000_SeparateAdmissionIntakeAndStudentDetailsForms")]
public class SeparateAdmissionIntakeAndStudentDetailsForms : Migration
{
	private const string Offerings = "AppAdmissionOfferings";
	private const string LayoutColumn = "AdmittedStudentFormDefinitionId";
	private const string LayoutIndex = "IX_AppAdmissionOfferings_AdmittedStudentFormDefinitionId";
	private const string LayoutForeignKey = "FK_AppAdmissionOfferings_AppAdmissionFormDefinitions_AdmittedS~";

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<Guid>(LayoutColumn, Offerings, type: "uuid", nullable: true);
		migrationBuilder.CreateIndex(LayoutIndex, Offerings, LayoutColumn);
		migrationBuilder.AddForeignKey(LayoutForeignKey, Offerings, LayoutColumn, "AppAdmissionFormDefinitions",
			principalColumn: "Id", onDelete: ReferentialAction.Restrict);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropForeignKey(LayoutForeignKey, Offerings);
		migrationBuilder.DropIndex(LayoutIndex, Offerings);
		migrationBuilder.DropColumn(LayoutColumn, Offerings);
	}
}
