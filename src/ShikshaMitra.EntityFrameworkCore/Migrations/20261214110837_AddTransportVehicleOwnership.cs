using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddTransportVehicleOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "OwnershipType",
                table: "AppTransportVehicles",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RegisteredOwnerName",
                table: "AppTransportVehicles",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TransportProviderId",
                table: "AppTransportVehicles",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AppTransportProviders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    AcademicMediumId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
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
                    table.PrimaryKey("PK_AppTransportProviders", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportVehicles_TransportProviderId",
                table: "AppTransportVehicles",
                column: "TransportProviderId");

            migrationBuilder.CreateIndex(
                name: "IX_AppTransportProviders_TenantId_AcademicMediumId_NormalizedN~",
                table: "AppTransportProviders",
                columns: new[] { "TenantId", "AcademicMediumId", "NormalizedName" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.AddForeignKey(
                name: "FK_AppTransportVehicles_AppTransportProviders_TransportProvide~",
                table: "AppTransportVehicles",
                column: "TransportProviderId",
                principalTable: "AppTransportProviders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AppTransportVehicles_AppTransportProviders_TransportProvide~",
                table: "AppTransportVehicles");

            migrationBuilder.DropTable(
                name: "AppTransportProviders");

            migrationBuilder.DropIndex(
                name: "IX_AppTransportVehicles_TransportProviderId",
                table: "AppTransportVehicles");

            migrationBuilder.DropColumn(
                name: "OwnershipType",
                table: "AppTransportVehicles");

            migrationBuilder.DropColumn(
                name: "RegisteredOwnerName",
                table: "AppTransportVehicles");

            migrationBuilder.DropColumn(
                name: "TransportProviderId",
                table: "AppTransportVehicles");
        }
    }
}
