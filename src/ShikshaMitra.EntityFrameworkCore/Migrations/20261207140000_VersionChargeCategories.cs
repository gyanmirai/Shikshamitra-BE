using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261207140000_VersionChargeCategories")]
public class VersionChargeCategories : Migration
{
	private const string Table = "Finance_ChargeCategories";
	private const string CurrentFamilyIndex = "IX_Finance_ChargeCategories_CurrentFamily";
	private const string FamilyVersionIndex = "IX_Finance_ChargeCategories_FamilyVersion";

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<Guid>("RevisionFamilyId", Table, type: "uuid", nullable: true);
		migrationBuilder.Sql("""UPDATE "Finance_ChargeCategories" SET "RevisionFamilyId" = "Id";""");
		migrationBuilder.AlterColumn<Guid>("RevisionFamilyId", Table,
			type: "uuid", nullable: false, oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
		migrationBuilder.AddColumn<int>("VersionNumber", Table, type: "integer", nullable: false, defaultValue: 1);
		migrationBuilder.Sql("""ALTER TABLE "Finance_ChargeCategories" ALTER COLUMN "VersionNumber" DROP DEFAULT;""");
		migrationBuilder.AddColumn<DateTimeOffset>("SupersededAt", Table, type: "timestamp with time zone", nullable: true);
		migrationBuilder.CreateIndex(FamilyVersionIndex, Table, new[] { "RevisionFamilyId", "VersionNumber" }, unique: true);
		migrationBuilder.CreateIndex(CurrentFamilyIndex, Table, "RevisionFamilyId", unique: true,
			filter: "\"SupersededAt\" IS NULL AND \"IsDeleted\" = false");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			DO $$
			BEGIN
				IF EXISTS (SELECT 1 FROM "Finance_ChargeCategories" WHERE "VersionNumber" > 1) THEN
					RAISE EXCEPTION 'Charge category versions are in use. Preserve version references and apply a forward fix.';
				END IF;
			END $$;
			""");
		migrationBuilder.DropIndex(CurrentFamilyIndex, Table);
		migrationBuilder.DropIndex(FamilyVersionIndex, Table);
		migrationBuilder.DropColumn("SupersededAt", Table);
		migrationBuilder.DropColumn("VersionNumber", Table);
		migrationBuilder.DropColumn("RevisionFamilyId", Table);
	}
}
