using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddTransportAttendanceRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppTransportAttendanceRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    AcademicMediumId = table.Column<Guid>(type: "uuid", nullable: false),
                    AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScheduledTripId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    RouteName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    TripName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Direction = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: false),
                    Vehicle = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    StartTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    EndTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    StopsJson = table.Column<string>(type: "jsonb", nullable: false),
                    RidersJson = table.Column<string>(type: "jsonb", nullable: false),
                    EventsJson = table.Column<string>(type: "jsonb", nullable: false),
                    ExtraProperties = table.Column<string>(type: "text", nullable: false),
                    ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastModifierId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppTransportAttendanceRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppTransportAttendanceRuns_AppTransportScheduledTrips_Sched~",
                        column: x => x.ScheduledTripId,
                        principalTable: "AppTransportScheduledTrips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportAttendanceRuns_ScheduledTripId",
                table: "AppTransportAttendanceRuns",
                column: "ScheduledTripId");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportAttendanceRuns_TenantId_AcademicMediumId_Academ~",
                table: "AppTransportAttendanceRuns",
                columns: new[] { "TenantId", "AcademicMediumId", "AcademicYearId", "ServiceDate" });

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportAttendanceRuns_TenantId_ScheduledTripId_Service~",
                table: "AppTransportAttendanceRuns",
                columns: new[] { "TenantId", "ScheduledTripId", "ServiceDate" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppTransportAttendanceRuns");
        }
    }
}
