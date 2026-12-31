using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261231110000_AddDirectMobilePushDeliveries")]
public class AddDirectMobilePushDeliveries : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "DirectMobilePushDeliveries",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                InboxItemId = table.Column<Guid>(type: "uuid", nullable: false),
                SubscriptionId = table.Column<Guid>(type: "uuid", nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                AttemptNumber = table.Column<int>(type: "integer", nullable: false),
                NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ProviderMessageId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                ErrorCode = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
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
                table.PrimaryKey("PK_DirectMobilePushDeliveries", x => x.Id);
                table.UniqueConstraint("AK_DirectMobilePushDeliveries_TenantId_Id", x => new { x.TenantId, x.Id });
                table.ForeignKey("FK_DirectPush_Inbox", x => new { x.TenantId, x.InboxItemId },
                    "NotificationInboxItems", new[] { "TenantId", "Id" }, onDelete: ReferentialAction.Cascade);
                table.ForeignKey("FK_DirectPush_Device", x => new { x.TenantId, x.SubscriptionId },
                    "MobilePushSubscriptions", new[] { "TenantId", "Id" }, onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex("UX_DirectPush_Inbox_Device", "DirectMobilePushDeliveries", new[] { "TenantId", "InboxItemId", "SubscriptionId" }, unique: true);
        migrationBuilder.CreateIndex("IX_DirectPush_Queue", "DirectMobilePushDeliveries", new[] { "TenantId", "Status", "NextAttemptAt" });
        migrationBuilder.CreateIndex("IX_DirectPush_Device", "DirectMobilePushDeliveries", new[] { "TenantId", "SubscriptionId" });
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("DirectMobilePushDeliveries");
}
