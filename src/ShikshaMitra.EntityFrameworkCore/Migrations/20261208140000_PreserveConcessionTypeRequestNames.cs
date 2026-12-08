using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261208140000_PreserveConcessionTypeRequestNames")]
public class PreserveConcessionTypeRequestNames : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<string>("OriginalRequestName", "Finance_ConcessionTypes",
			type: "character varying(100)", maxLength: 100, nullable: true);
		migrationBuilder.AddColumn<string>("ConcessionTypeNameSnapshot", "Finance_ConcessionRequests",
			type: "character varying(100)", maxLength: 100, nullable: true);
		migrationBuilder.AddColumn<string>("ConcessionTypeDisplayName", "Finance_ConcessionRequests",
			type: "character varying(100)", maxLength: 100, nullable: true);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			DO $$
			BEGIN
				IF EXISTS (SELECT 1 FROM "Finance_ConcessionTypes" WHERE "OriginalRequestName" IS NOT NULL)
					OR EXISTS (SELECT 1 FROM "Finance_ConcessionRequests"
						WHERE "ConcessionTypeNameSnapshot" IS NOT NULL OR "ConcessionTypeDisplayName" IS NOT NULL) THEN
					RAISE EXCEPTION 'Concession type names have been recorded on requests. Preserve the history and apply a forward fix.';
				END IF;
			END $$;
			""");
		migrationBuilder.DropColumn("ConcessionTypeNameSnapshot", "Finance_ConcessionRequests");
		migrationBuilder.DropColumn("ConcessionTypeDisplayName", "Finance_ConcessionRequests");
		migrationBuilder.DropColumn("OriginalRequestName", "Finance_ConcessionTypes");
	}
}
