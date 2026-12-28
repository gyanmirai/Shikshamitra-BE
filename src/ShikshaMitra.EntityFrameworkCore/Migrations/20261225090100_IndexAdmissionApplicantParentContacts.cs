using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261225090100_IndexAdmissionApplicantParentContacts")]
public class IndexAdmissionApplicantParentContacts : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<string[]>("ParentContactLookupKeys", "AppAdmissionApplicants", type: "text[]", nullable: true);
		migrationBuilder.Sql(AdmissionApplicantContactLookupMigration.Checkpoint);
		migrationBuilder.AlterColumn<string[]>("ParentContactLookupKeys", "AppAdmissionApplicants", type: "text[]", nullable: false,
			oldClrType: typeof(string[]), oldType: "text[]", oldNullable: true);
		migrationBuilder.CreateIndex("IX_AdmissionApplicant_ParentContactLookupKeys", "AppAdmissionApplicants", "ParentContactLookupKeys")
			.Annotation("Npgsql:IndexMethod", "gin");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex("IX_AdmissionApplicant_ParentContactLookupKeys", "AppAdmissionApplicants");
		migrationBuilder.DropColumn("ParentContactLookupKeys", "AppAdmissionApplicants");
	}
}
