using System;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.Employees;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class ProtectEmployeeDataAndScopePayrollMonths : Migration
    {
        private static void RequireEmptyEmployeeStorage(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "AppEmployees", "AppEmployeePayrollDetails", "HR_PayslipDocuments" IN ACCESS EXCLUSIVE MODE;
                DO $hr$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "AppEmployees")
                        OR EXISTS (SELECT 1 FROM "AppEmployeePayrollDetails")
                        OR EXISTS (SELECT 1 FROM "HR_PayslipDocuments") THEN
                        RAISE EXCEPTION 'Employee field protection requires empty HR storage. Use a fresh database or a separately approved data conversion.';
                    END IF;
                END $hr$;
                """);
        }

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "AppEmployees", "AppEmployeePayrollDetails", "HR_PayslipDocuments" IN ACCESS EXCLUSIVE MODE;
                """);

            migrationBuilder.DropIndex(
                name: "IX_Employees_TenantId_AdharNo_Unique",
                table: "AppEmployees");

            migrationBuilder.DropIndex(
                name: "IX_Employees_TenantId_PanNo_Unique",
                table: "AppEmployees");

            migrationBuilder.AlterColumn<string>(
                name: "FactsJson",
                table: "HR_PayslipDocuments",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "jsonb");

            migrationBuilder.AlterColumn<decimal>(
                name: "Dependent_Percentage",
                table: "AppPayElements",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(float),
                oldType: "real",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "Dependent_Amount",
                table: "AppPayElements",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true,
                oldClrType: typeof(float),
                oldType: "real",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "PanNo",
                table: "AppEmployees",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(10)",
                oldMaxLength: 10);

            migrationBuilder.AlterColumn<string>(
                name: "AdharNo",
                table: "AppEmployees",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(12)",
                oldMaxLength: 12);

            migrationBuilder.AddColumn<string>(
                name: "AdharLookup",
                table: "AppEmployees",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PanLookup",
                table: "AppEmployees",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "IfscCode",
                table: "AppEmployeePayrollDetails",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(11)",
                oldMaxLength: 11,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "BranchName",
                table: "AppEmployeePayrollDetails",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "BankName",
                table: "AppEmployeePayrollDetails",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "AccountNumber",
                table: "AppEmployeePayrollDetails",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(50)",
                oldMaxLength: 50,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "AccountHolderName",
                table: "AppEmployeePayrollDetails",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.Sql(HrProtectionStorageMigration.ConversionCommand);

            migrationBuilder.AlterColumn<string>(
                name: "AdharLookup",
                table: "AppEmployees",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "PanLookup",
                table: "AppEmployees",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.CreateTable(
                name: "HR_PayrollMonthRevisions",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Month = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Revision = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HR_PayrollMonthRevisions", x => new { x.TenantId, x.Month });
                });

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantId_AdharLookup_Unique",
                table: "AppEmployees",
                columns: new[] { "TenantId", "AdharLookup" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantId_PanLookup_Unique",
                table: "AppEmployees",
                columns: new[] { "TenantId", "PanLookup" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            RequireEmptyEmployeeStorage(migrationBuilder);

            migrationBuilder.DropTable(
                name: "HR_PayrollMonthRevisions");

            migrationBuilder.DropIndex(
                name: "IX_Employees_TenantId_AdharLookup_Unique",
                table: "AppEmployees");

            migrationBuilder.DropIndex(
                name: "IX_Employees_TenantId_PanLookup_Unique",
                table: "AppEmployees");

            migrationBuilder.DropColumn(
                name: "AdharLookup",
                table: "AppEmployees");

            migrationBuilder.DropColumn(
                name: "PanLookup",
                table: "AppEmployees");

            migrationBuilder.AlterColumn<string>(
                name: "FactsJson",
                table: "HR_PayslipDocuments",
                type: "jsonb",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<float>(
                name: "Dependent_Percentage",
                table: "AppPayElements",
                type: "real",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<float>(
                name: "Dependent_Amount",
                table: "AppPayElements",
                type: "real",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,2)",
                oldPrecision: 18,
                oldScale: 2,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "PanNo",
                table: "AppEmployees",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "AdharNo",
                table: "AppEmployees",
                type: "character varying(12)",
                maxLength: 12,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "IfscCode",
                table: "AppEmployeePayrollDetails",
                type: "character varying(11)",
                maxLength: 11,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "BranchName",
                table: "AppEmployeePayrollDetails",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "BankName",
                table: "AppEmployeePayrollDetails",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "AccountNumber",
                table: "AppEmployeePayrollDetails",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "AccountHolderName",
                table: "AppEmployeePayrollDetails",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantId_AdharNo_Unique",
                table: "AppEmployees",
                columns: new[] { "TenantId", "AdharNo" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantId_PanNo_Unique",
                table: "AppEmployees",
                columns: new[] { "TenantId", "PanNo" },
                unique: true,
                filter: "\"IsDeleted\" = false");
        }
    }
}
