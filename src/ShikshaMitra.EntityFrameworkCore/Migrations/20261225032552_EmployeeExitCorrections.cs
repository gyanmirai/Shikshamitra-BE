using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class EmployeeExitCorrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "LastEmploymentDay",
                table: "HR_PayrollRunItems",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StatusBeforeExit",
                table: "AppEmployees",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "StatusDateBeforeExit",
                table: "AppEmployees",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RecordedByExit",
                table: "AppEmployeeLeaveEarlyReturns",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "AppEmployeeExitCorrections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<int>(type: "integer", nullable: false),
                    PreviousLastDay = table.Column<DateOnly>(type: "date", nullable: false),
                    NewLastDay = table.Column<DateOnly>(type: "date", nullable: true),
                    Reason = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    RequestedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    DecidedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DecisionRemarks = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: true),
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
                    table.PrimaryKey("PK_AppEmployeeExitCorrections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppEmployeeExitCorrections_AppEmployees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "AppEmployees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppEmployeeExitCorrections_EmployeeId",
                table: "AppEmployeeExitCorrections",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeExitCorrections_Employee",
                table: "AppEmployeeExitCorrections",
                columns: new[] { "TenantId", "EmployeeId", "CreationTime" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppEmployeeExitCorrections");

            migrationBuilder.DropColumn(
                name: "LastEmploymentDay",
                table: "HR_PayrollRunItems");

            migrationBuilder.DropColumn(
                name: "StatusBeforeExit",
                table: "AppEmployees");

            migrationBuilder.DropColumn(
                name: "StatusDateBeforeExit",
                table: "AppEmployees");

            migrationBuilder.DropColumn(
                name: "RecordedByExit",
                table: "AppEmployeeLeaveEarlyReturns");
        }
    }
}
