using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class SchoolSupportDiagnostics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SchoolSupportGrants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetTenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperatorId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RevokedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    RevokedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SchoolSupportGrants", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SchoolSupportReads",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GrantId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccessedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SchoolSupportReads", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SchoolSupportReads_SchoolSupportGrants_GrantId",
                        column: x => x.GrantId,
                        principalTable: "SchoolSupportGrants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SchoolSupportGrants_OperatorId_ExpiresAtUtc",
                table: "SchoolSupportGrants",
                columns: new[] { "OperatorId", "ExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SchoolSupportGrants_TargetTenantId_ApprovedAtUtc",
                table: "SchoolSupportGrants",
                columns: new[] { "TargetTenantId", "ApprovedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SchoolSupportGrants_TargetTenantId_CaseId",
                table: "SchoolSupportGrants",
                columns: new[] { "TargetTenantId", "CaseId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SchoolSupportReads_GrantId_AccessedAtUtc",
                table: "SchoolSupportReads",
                columns: new[] { "GrantId", "AccessedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SchoolSupportReads");

            migrationBuilder.DropTable(
                name: "SchoolSupportGrants");
        }
    }
}
