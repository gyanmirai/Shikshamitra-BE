using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Students;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261224180000_ProtectStudentSensitiveData")]
public sealed class ProtectStudentSensitiveData : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		foreach (var column in new[] { "FatherDetails_AadharNo", "MotherDetails_AadharNo", "GuardianDetails_AadharNo" })
			migrationBuilder.AlterColumn<string>(name: column, table: "StudentFamilyDetails",
				type: "text", nullable: true, oldClrType: typeof(string), oldType: "character varying(20)",
				oldMaxLength: 20, oldNullable: true);
		migrationBuilder.DropIndex(name: "IX_StudentBankDetails_AccountNo", table: "StudentBankDetails");
		migrationBuilder.AlterColumn<string>(name: "AccountNo", table: "StudentBankDetails", type: "text",
			nullable: true, oldClrType: typeof(string), oldType: "character varying(50)", oldMaxLength: 50, oldNullable: true);
		migrationBuilder.Sql(StudentProtectionStorageMigration.ConversionCommand);
	}

	protected override void Down(MigrationBuilder migrationBuilder) =>
		throw new NotSupportedException("Protected student storage requires coordinated backup restoration for recovery.");
}
