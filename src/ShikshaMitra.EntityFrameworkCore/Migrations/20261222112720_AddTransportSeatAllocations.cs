using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddTransportSeatAllocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppTransportSeatAllocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScheduledTripId = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: false),
                    LayoutId = table.Column<Guid>(type: "uuid", nullable: false),
                    Direction = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Row = table.Column<int>(type: "integer", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    EffectiveFrom = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EffectiveTo = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExtraProperties = table.Column<string>(type: "text", nullable: false),
                    ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastModifierId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppTransportSeatAllocations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppTransportSeatAllocations_AppTransportMemberRouteAssignme~",
                        column: x => x.AssignmentId,
                        principalTable: "AppTransportMemberRouteAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AppTransportSeatAllocations_AppTransportScheduledTrips_Sche~",
                        column: x => x.ScheduledTripId,
                        principalTable: "AppTransportScheduledTrips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AppTransportSeatAllocations_AppTransportVehicleSeatLayouts_~",
                        column: x => x.LayoutId,
                        principalTable: "AppTransportVehicleSeatLayouts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportSeatAllocations_AssignmentId_Direction_Effectiv~",
                table: "AppTransportSeatAllocations",
                columns: new[] { "AssignmentId", "Direction", "EffectiveTo" });

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportSeatAllocations_LayoutId",
                table: "AppTransportSeatAllocations",
                column: "LayoutId");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportSeatAllocations_ScheduledTripId_Row_Position",
                table: "AppTransportSeatAllocations",
                columns: new[] { "ScheduledTripId", "Row", "Position" },
                unique: true,
                filter: "\"EffectiveTo\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportSeatAllocations_TenantId_AcademicYearId_Schedul~",
                table: "AppTransportSeatAllocations",
                columns: new[] { "TenantId", "AcademicYearId", "ScheduledTripId", "EffectiveFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportSeatAllocations_VehicleId_EffectiveTo",
                table: "AppTransportSeatAllocations",
                columns: new[] { "VehicleId", "EffectiveTo" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppTransportSeatAllocations");
        }
    }
}
