using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261224100000_AddMobilePushSubscriptions")]
public class AddMobilePushSubscriptions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "MobilePushSubscriptions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                InstallationId = table.Column<Guid>(type: "uuid", nullable: false),
                ProtectedToken = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: false),
                IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                LastActivityAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ExtraProperties = table.Column<string>(type: "text", nullable: false),
                ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
                LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierId = table.Column<Guid>(type: "uuid", nullable: true),
                IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                DeleterId = table.Column<Guid>(type: "uuid", nullable: true),
                DeletionTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MobilePushSubscriptions", x => x.Id);
                table.UniqueConstraint("AK_MobilePushSubscriptions_TenantId_Id", x => new { x.TenantId, x.Id });
            });

        migrationBuilder.CreateIndex(
            name: "IX_MobilePushSubscriptions_TenantId_UserId_InstallationId",
            table: "MobilePushSubscriptions",
            columns: new[] { "TenantId", "UserId", "InstallationId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_MobilePushSubscriptions_TenantId_UserId_IsEnabled",
            table: "MobilePushSubscriptions",
            columns: new[] { "TenantId", "UserId", "IsEnabled" });
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "MobilePushSubscriptions");
}
