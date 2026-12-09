using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261208153000_VersionTransactionCategories")]
public class VersionTransactionCategories : Migration
{
	private const string Table = "Finance_TransactionCategories";
	private const string CurrentFilter = "\"IsDeleted\" = false AND \"SupersededAt\" IS NULL";
	private const string CodeIndex = "IX_Finance_TransactionCategories_TenantId_AcademicYearId_Categ~";
	private const string NameIndex = "IX_Finance_TransactionCategories_TenantId_AcademicYearId_Cate~1";
	private const string CurrentFamilyIndex = "IX_Finance_TransactionCategories_CurrentFamily";
	private const string FamilyVersionIndex = "IX_Finance_TransactionCategories_FamilyVersion";

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<Guid>("RevisionFamilyId", Table, type: "uuid", nullable: true);
		migrationBuilder.Sql("""UPDATE "Finance_TransactionCategories" SET "RevisionFamilyId" = "Id";""");
		migrationBuilder.AlterColumn<Guid>("RevisionFamilyId", Table, type: "uuid", nullable: false,
			oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
		migrationBuilder.AddColumn<DateTimeOffset>("SupersededAt", Table, type: "timestamp with time zone", nullable: true);
		migrationBuilder.AddColumn<string>("TransactionDisplayNameOverride", Table,
			type: "character varying(128)", maxLength: 128, nullable: true);
		DropBusinessKeyIndexes(migrationBuilder);
		CreateBusinessKeyIndexes(migrationBuilder, "\"SupersededAt\" IS NULL", CurrentFilter);
		migrationBuilder.CreateIndex(CurrentFamilyIndex, Table, "RevisionFamilyId", unique: true, filter: CurrentFilter);
		migrationBuilder.CreateIndex(FamilyVersionIndex, Table, new[] { "RevisionFamilyId", "Version" }, unique: true);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			DO $$
			BEGIN
				IF EXISTS (SELECT 1 FROM "Finance_TransactionCategories" WHERE "SupersededAt" IS NOT NULL) THEN
					RAISE EXCEPTION 'Transaction category revisions are in use. Preserve version references and apply a forward fix.';
				END IF;
			END;
			$$;
			""");
		migrationBuilder.DropIndex(CurrentFamilyIndex, Table);
		migrationBuilder.DropIndex(FamilyVersionIndex, Table);
		DropBusinessKeyIndexes(migrationBuilder);
		CreateBusinessKeyIndexes(migrationBuilder, null, "\"IsDeleted\" = false");
		migrationBuilder.DropColumn("SupersededAt", Table);
		migrationBuilder.DropColumn("RevisionFamilyId", Table);
		migrationBuilder.DropColumn("TransactionDisplayNameOverride", Table);
	}

	private static void DropBusinessKeyIndexes(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex(CodeIndex, Table);
		migrationBuilder.DropIndex(NameIndex, Table);
	}

	private static void CreateBusinessKeyIndexes(MigrationBuilder migrationBuilder, string? codeFilter, string nameFilter)
	{
		migrationBuilder.CreateIndex(CodeIndex, Table,
			new[] { "TenantId", "AcademicYearId", "CategoryType", "NormalizedCode" }, unique: true, filter: codeFilter);
		migrationBuilder.CreateIndex(NameIndex, Table,
			new[] { "TenantId", "AcademicYearId", "CategoryType", "NormalizedName" }, unique: true, filter: nameFilter);
	}
}
