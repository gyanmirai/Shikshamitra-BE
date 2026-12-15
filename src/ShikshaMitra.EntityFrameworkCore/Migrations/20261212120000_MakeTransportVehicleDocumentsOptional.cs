using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261212120000_MakeTransportVehicleDocumentsOptional")]
public class MakeTransportVehicleDocumentsOptional : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			UPDATE "AppTransportRequiredVehicleDocuments"
			SET "IsRequired" = FALSE
			WHERE "IsRequired" = TRUE;
			""");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		// The original per-document flags cannot be inferred after normalization.
	}
}
