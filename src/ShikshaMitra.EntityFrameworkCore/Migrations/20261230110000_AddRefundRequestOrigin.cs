using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261230110000_AddRefundRequestOrigin")]
public class AddRefundRequestOrigin : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "RequestOrigin",
            table: "Finance_FeeRefundRequests",
            type: "character varying(10)",
            maxLength: 10,
            nullable: false,
            defaultValue: "Staff");

        // The family command receipt is server-generated in the same transaction as
        // request creation. Match its tenant, year, payer and original actor.
        migrationBuilder.Sql("""
            UPDATE "Finance_FeeRefundRequests" AS refund
            SET "RequestOrigin" = 'Parent'
            WHERE EXISTS (
                SELECT 1
                FROM "Finance_AuditEvents" AS receipt
                WHERE receipt."SubModuleCode" = 'family'
                  AND receipt."EntityType" = 'family_command_receipt'
                  AND receipt."Action" = 'refund_create'
                  AND receipt."EntityId" = refund."Id"
                  AND receipt."TenantId" IS NOT DISTINCT FROM refund."TenantId"
                  AND receipt."AcademicYearId" = refund."AcademicYearId"
                  AND receipt."StudentId" = refund."StudentId"
                  AND receipt."ActorUserId" = COALESCE(refund."CreatorId", refund."SubmittedByUserId")
            );
            """);

        migrationBuilder.AddCheckConstraint(
            name: "CK_FeeRefundRequests_RequestOrigin",
            table: "Finance_FeeRefundRequests",
            sql: "\"RequestOrigin\" IN ('Staff', 'Parent')");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_FeeRefundRequests_RequestOrigin",
            table: "Finance_FeeRefundRequests");

        migrationBuilder.DropColumn("RequestOrigin", "Finance_FeeRefundRequests");
    }
}

