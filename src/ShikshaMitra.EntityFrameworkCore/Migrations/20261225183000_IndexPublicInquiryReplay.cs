using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261225183000_IndexPublicInquiryReplay")]
public class IndexPublicInquiryReplay : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			CREATE INDEX "IX_AdmissionInquiry_PublicRequestReplay" ON "AppAdmissionInquiries"
			("AdmissionCycleId", (CAST("ExtraProperties" AS jsonb)->>'AdmissionPublicSubmissionLinkId'),
			 (CAST("ExtraProperties" AS jsonb)->>'AdmissionPublicSubmissionRequestId'), "Id")
			WHERE NOT "IsDeleted";
			CREATE INDEX "IX_AdmissionInquiry_PublicFingerprintReplay" ON "AppAdmissionInquiries"
			("AdmissionCycleId", (CAST("ExtraProperties" AS jsonb)->>'AdmissionPublicSubmissionLinkId'),
			 (CAST("ExtraProperties" AS jsonb)->>'AdmissionPublicSubmissionFingerprint'), "Id")
			WHERE NOT "IsDeleted";
			""");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			DROP INDEX "IX_AdmissionInquiry_PublicRequestReplay";
			DROP INDEX "IX_AdmissionInquiry_PublicFingerprintReplay";
			""");
	}
}
