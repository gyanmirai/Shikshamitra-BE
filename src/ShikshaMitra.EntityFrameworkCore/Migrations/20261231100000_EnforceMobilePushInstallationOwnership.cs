using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261231100000_EnforceMobilePushInstallationOwnership")]
public class EnforceMobilePushInstallationOwnership : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		// Old clients could leave several owners enabled. Require a fresh authenticated
		// registration before using an ambiguous installation for delivery.
		migrationBuilder.Sql("""
			UPDATE "MobilePushSubscriptions" SET "IsEnabled" = false
			WHERE "IsEnabled" = true AND "InstallationId" IN (
				SELECT "InstallationId" FROM "MobilePushSubscriptions"
				WHERE "IsEnabled" = true AND "IsDeleted" = false
				GROUP BY "InstallationId" HAVING COUNT(*) > 1);
			""");
		migrationBuilder.CreateIndex("UX_MobilePush_Active_Installation", "MobilePushSubscriptions", "InstallationId",
			unique: true, filter: "\"IsEnabled\" = true AND \"IsDeleted\" = false");
	}

	protected override void Down(MigrationBuilder migrationBuilder) =>
		migrationBuilder.DropIndex("UX_MobilePush_Active_Installation", "MobilePushSubscriptions");
}
