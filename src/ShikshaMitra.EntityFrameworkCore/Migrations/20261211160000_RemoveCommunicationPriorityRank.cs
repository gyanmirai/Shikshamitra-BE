using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261211160000_RemoveCommunicationPriorityRank")]
public class RemoveCommunicationPriorityRank : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE "CommunicationApprovalRules" AS rule
            SET "ImportanceLevel" = priority."LegacyLevel"
            FROM "CommunicationPriorities" AS priority
            WHERE rule."PriorityId" = priority."Id"
              AND rule."TenantId" IS NOT DISTINCT FROM priority."TenantId"
              AND rule."ImportanceLevel" IS DISTINCT FROM priority."LegacyLevel";
            """);

        migrationBuilder.DropIndex("UX_CommunicationPriority_Rank", "CommunicationPriorities");
        migrationBuilder.DropCheckConstraint("CK_CommunicationPriority_Rank", "CommunicationPriorities");
        migrationBuilder.DropColumn("Rank", "CommunicationPriorities");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException(
            "The original communication priority ranks can only be recovered from a pre-migration database backup.");
    }
}
