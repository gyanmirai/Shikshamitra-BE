using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddTransportRoutePlanning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AppTransportRouteStops_RouteId_StopId",
                table: "AppTransportRouteStops");

            migrationBuilder.DropIndex(
                name: "IX_AppTransportRouteStops_RouteId_StopSequence",
                table: "AppTransportRouteStops");

            migrationBuilder.AddColumn<decimal>(
                name: "Latitude",
                table: "AppTransportStops",
                type: "numeric(9,6)",
                precision: 9,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Longitude",
                table: "AppTransportStops",
                type: "numeric(9,6)",
                precision: 9,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsPlanningDraft",
                table: "AppTransportRoutes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "PublishedAt",
                table: "AppTransportRoutes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AppTransportScheduledTrips",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    AcademicMediumId = table.Column<Guid>(type: "uuid", nullable: false),
                    RouteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Direction = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: false),
                    OperatingDays = table.Column<int[]>(type: "integer[]", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    EndTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    SeatCapacity = table.Column<int>(type: "integer", nullable: true),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: true),
                    DriverStaffId = table.Column<Guid>(type: "uuid", nullable: true),
                    AttendantStaffId = table.Column<Guid>(type: "uuid", nullable: true),
                    NeedsReview = table.Column<bool>(type: "boolean", nullable: false),
                    LegacyDirection = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: true),
                    PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("PK_AppTransportScheduledTrips", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppTransportScheduledTrips_AppTransportRoutes_RouteId",
                        column: x => x.RouteId,
                        principalTable: "AppTransportRoutes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AppTransportScheduledTrips_AppTransportStaff_AttendantStaff~",
                        column: x => x.AttendantStaffId,
                        principalTable: "AppTransportStaff",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AppTransportScheduledTrips_AppTransportStaff_DriverStaffId",
                        column: x => x.DriverStaffId,
                        principalTable: "AppTransportStaff",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AppTransportScheduledTrips_AppTransportVehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "AppTransportVehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AppTransportLegacyTripLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    AcademicMediumId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScheduledTripId = table.Column<Guid>(type: "uuid", nullable: false),
                    Direction = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: false),
                    Reviewed = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_AppTransportLegacyTripLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppTransportLegacyTripLinks_AppTransportMemberRouteAssignme~",
                        column: x => x.AssignmentId,
                        principalTable: "AppTransportMemberRouteAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AppTransportLegacyTripLinks_AppTransportScheduledTrips_Sche~",
                        column: x => x.ScheduledTripId,
                        principalTable: "AppTransportScheduledTrips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AppTransportScheduledTripStops",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    ScheduledTripId = table.Column<Guid>(type: "uuid", nullable: false),
                    StopId = table.Column<Guid>(type: "uuid", nullable: false),
                    Order = table.Column<int>(type: "integer", nullable: false),
                    ArrivalTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    DepartureTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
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
                    table.PrimaryKey("PK_AppTransportScheduledTripStops", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppTransportScheduledTripStops_AppTransportScheduledTrips_S~",
                        column: x => x.ScheduledTripId,
                        principalTable: "AppTransportScheduledTrips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AppTransportScheduledTripStops_AppTransportStops_StopId",
                        column: x => x.StopId,
                        principalTable: "AppTransportStops",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportRouteStops_RouteId_StopId",
                table: "AppTransportRouteStops",
                columns: new[] { "RouteId", "StopId" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportRouteStops_RouteId_StopSequence",
                table: "AppTransportRouteStops",
                columns: new[] { "RouteId", "StopSequence" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportLegacyTripLinks_AssignmentId",
                table: "AppTransportLegacyTripLinks",
                column: "AssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportLegacyTripLinks_ScheduledTripId",
                table: "AppTransportLegacyTripLinks",
                column: "ScheduledTripId");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportLegacyTripLinks_TenantId_AcademicMediumId_Assig~",
                table: "AppTransportLegacyTripLinks",
                columns: new[] { "TenantId", "AcademicMediumId", "AssignmentId", "Direction" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportScheduledTrips_AttendantStaffId",
                table: "AppTransportScheduledTrips",
                column: "AttendantStaffId");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportScheduledTrips_DriverStaffId",
                table: "AppTransportScheduledTrips",
                column: "DriverStaffId");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportScheduledTrips_RouteId",
                table: "AppTransportScheduledTrips",
                column: "RouteId");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportScheduledTrips_TenantId_AcademicMediumId_RouteI~",
                table: "AppTransportScheduledTrips",
                columns: new[] { "TenantId", "AcademicMediumId", "RouteId", "LegacyDirection" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportScheduledTrips_VehicleId",
                table: "AppTransportScheduledTrips",
                column: "VehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportScheduledTripStops_ScheduledTripId_Order",
                table: "AppTransportScheduledTripStops",
                columns: new[] { "ScheduledTripId", "Order" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportScheduledTripStops_ScheduledTripId_StopId",
                table: "AppTransportScheduledTripStops",
                columns: new[] { "ScheduledTripId", "StopId" },
                unique: true,
                filter: "\"IsDeleted\" = FALSE");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportScheduledTripStops_StopId",
                table: "AppTransportScheduledTripStops",
                column: "StopId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppTransportLegacyTripLinks");

            migrationBuilder.DropTable(
                name: "AppTransportScheduledTripStops");

            migrationBuilder.DropTable(
                name: "AppTransportScheduledTrips");

            migrationBuilder.DropIndex(
                name: "IX_AppTransportRouteStops_RouteId_StopId",
                table: "AppTransportRouteStops");

            migrationBuilder.DropIndex(
                name: "IX_AppTransportRouteStops_RouteId_StopSequence",
                table: "AppTransportRouteStops");

            migrationBuilder.DropColumn(
                name: "Latitude",
                table: "AppTransportStops");

            migrationBuilder.DropColumn(
                name: "Longitude",
                table: "AppTransportStops");

            migrationBuilder.DropColumn(
                name: "IsPlanningDraft",
                table: "AppTransportRoutes");

            migrationBuilder.DropColumn(
                name: "PublishedAt",
                table: "AppTransportRoutes");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportRouteStops_RouteId_StopId",
                table: "AppTransportRouteStops",
                columns: new[] { "RouteId", "StopId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportRouteStops_RouteId_StopSequence",
                table: "AppTransportRouteStops",
                columns: new[] { "RouteId", "StopSequence" },
                unique: true);
        }
    }
}
