using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    public partial class AddFamilyCommunication : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FamilyAppointments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExtraProperties = table.Column<string>(type: "text", nullable: false),
                    ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastModifierId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    DeleterId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletionTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StudentId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequesterId = table.Column<Guid>(type: "uuid", nullable: false),
                    TeacherId = table.Column<Guid>(type: "uuid", nullable: false),
                    TeacherName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    StartAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DurationMinutes = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    DeclineReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CancelledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table => table.PrimaryKey("PK_FamilyAppointments", x => x.Id));
            migrationBuilder.CreateIndex(name: "IX_FamilyAppointments_TenantId_RequesterId_CreatedAt", table: "FamilyAppointments", columns: new[] { "TenantId", "RequesterId", "CreatedAt" });
            migrationBuilder.CreateIndex(name: "IX_FamilyAppointments_TenantId_TeacherId_Status_StartAt", table: "FamilyAppointments", columns: new[] { "TenantId", "TeacherId", "Status", "StartAt" });

            migrationBuilder.CreateTable(
                name: "FamilySuggestions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExtraProperties = table.Column<string>(type: "text", nullable: false),
                    ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastModifierId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    DeleterId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletionTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SenderId = table.Column<Guid>(type: "uuid", nullable: false),
                    SenderName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    StandardId = table.Column<Guid>(type: "uuid", nullable: true),
                    DivisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Scope = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    Visibility = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_FamilySuggestions", x => x.Id));
            migrationBuilder.CreateIndex(name: "IX_FamilySuggestions_TenantId_SenderId_CreatedAt", table: "FamilySuggestions", columns: new[] { "TenantId", "SenderId", "CreatedAt" });
            migrationBuilder.CreateIndex(name: "IX_FamilySuggestions_TenantId_CreatedAt", table: "FamilySuggestions", columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.DropCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems");
            migrationBuilder.AddCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems", "\"DispatchId\" IS NOT NULL OR \"SourceType\" IN ('Communication.Announcement', 'Academic.SchoolSchedule', 'Communication.Appointment')");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM \"NotificationInboxItems\" WHERE \"SourceType\" = 'Communication.Appointment'");
            migrationBuilder.DropCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems");
            migrationBuilder.AddCheckConstraint("CK_NotificationInbox_DispatchOrDirectSource", "NotificationInboxItems", "\"DispatchId\" IS NOT NULL OR \"SourceType\" IN ('Communication.Announcement', 'Academic.SchoolSchedule')");
            migrationBuilder.DropTable("FamilyAppointments");
            migrationBuilder.DropTable("FamilySuggestions");
        }
    }
}
