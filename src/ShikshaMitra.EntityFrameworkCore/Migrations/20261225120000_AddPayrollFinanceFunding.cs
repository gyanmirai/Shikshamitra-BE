using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261225120000_AddPayrollFinanceFunding")]
public class AddPayrollFinanceFunding : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>("OpeningBalance", "Finance_BankAccounts", "numeric(18,2)",
            schema: ShikshaMitraConsts.DbSchema, nullable: true);
        migrationBuilder.AddColumn<System.Guid>("PayrollFundingVersion", "Finance_BankAccounts", "uuid",
            schema: ShikshaMitraConsts.DbSchema, nullable: true);
        migrationBuilder.Sql("""
            UPDATE "Finance_TransactionCategories"
            SET "IsActive" = TRUE, "EffectiveFrom" = NULL, "EffectiveTo" = NULL, "DeactivationReason" = NULL
            WHERE "CategoryType" = 1 AND upper(trim("Name")) = 'PAYROLL'
                AND NOT "IsDeleted" AND "SupersededAt" IS NULL;

            WITH missing AS (
                SELECT gen_random_uuid() AS id, year."TenantId", year."Id" AS year_id
                FROM "academic_Years" year
                WHERE NOT year."IsDeleted" AND NOT EXISTS (
                    SELECT 1 FROM "Finance_TransactionCategories" category
                    WHERE category."AcademicYearId" = year."Id"
                        AND category."TenantId" IS NOT DISTINCT FROM year."TenantId"
                        AND category."CategoryType" = 1 AND upper(trim(category."Name")) = 'PAYROLL'
                        AND NOT category."IsDeleted" AND category."SupersededAt" IS NULL))
            INSERT INTO "Finance_TransactionCategories"
                ("Id", "TenantId", "AcademicYearId", "CategoryType", "Code", "NormalizedCode", "Name",
                    "NormalizedName", "Description", "IsActive", "Version", "RevisionFamilyId", "ExtraProperties",
                    "ConcurrencyStamp", "CreationTime", "IsDeleted")
            SELECT id, "TenantId", year_id, 1, upper(replace(id::text,'-','')), upper(replace(id::text,'-','')),
                'Payroll', 'PAYROLL', 'Automatically recorded net salary payments.', TRUE, 1, id,
                '{}', CAST(gen_random_uuid() AS text), CURRENT_TIMESTAMP, FALSE
            FROM missing;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("OpeningBalance", "Finance_BankAccounts", ShikshaMitraConsts.DbSchema);
        migrationBuilder.DropColumn("PayrollFundingVersion", "Finance_BankAccounts", ShikshaMitraConsts.DbSchema);
    }
}
