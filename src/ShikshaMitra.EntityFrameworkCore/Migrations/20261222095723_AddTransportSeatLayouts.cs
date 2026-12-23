using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddTransportSeatLayouts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppTransportSeatLayouts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleTypeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    DefinitionJson = table.Column<string>(type: "text", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_AppTransportSeatLayouts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppTransportSeatLayouts_AppTransportVehicleTypes_VehicleTyp~",
                        column: x => x.VehicleTypeId,
                        principalTable: "AppTransportVehicleTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AppTransportVehicleSeatLayouts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateId = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleTypeId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    DefinitionJson = table.Column<string>(type: "text", nullable: false),
                    ExtraProperties = table.Column<string>(type: "text", nullable: false),
                    ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastModifierId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppTransportVehicleSeatLayouts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppTransportVehicleSeatLayouts_AppTransportSeatLayouts_Temp~",
                        column: x => x.TemplateId,
                        principalTable: "AppTransportSeatLayouts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AppTransportVehicleSeatLayouts_AppTransportVehicles_Vehicle~",
                        column: x => x.VehicleId,
                        principalTable: "AppTransportVehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportSeatLayouts_TenantId_AcademicYearId_NormalizedN~",
                table: "AppTransportSeatLayouts",
                columns: new[] { "TenantId", "AcademicYearId", "NormalizedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportSeatLayouts_TenantId_AcademicYearId_VehicleType~",
                table: "AppTransportSeatLayouts",
                columns: new[] { "TenantId", "AcademicYearId", "VehicleTypeId" });

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportSeatLayouts_VehicleTypeId",
                table: "AppTransportSeatLayouts",
                column: "VehicleTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportVehicleSeatLayouts_TemplateId",
                table: "AppTransportVehicleSeatLayouts",
                column: "TemplateId");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportVehicleSeatLayouts_TenantId_AcademicYearId",
                table: "AppTransportVehicleSeatLayouts",
                columns: new[] { "TenantId", "AcademicYearId" });

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportVehicleSeatLayouts_VehicleId_Version",
                table: "AppTransportVehicleSeatLayouts",
                columns: new[] { "VehicleId", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppTransportVehicleSeatLayouts");

            migrationBuilder.DropTable(
                name: "AppTransportSeatLayouts");
        }
    }
}
