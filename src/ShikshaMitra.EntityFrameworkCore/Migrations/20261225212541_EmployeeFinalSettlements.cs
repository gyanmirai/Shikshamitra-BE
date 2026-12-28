using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class EmployeeFinalSettlements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "FinalPayMonth",
                table: "AppEmployees",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "HR_EmployeeFinalSettlements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastDay = table.Column<DateOnly>(type: "date", nullable: false),
                    PayMonth = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    AcademicYearId = table.Column<Guid>(type: "uuid", nullable: true),
                    MonthlyGross = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    BasisDays = table.Column<decimal>(type: "numeric(9,2)", precision: 9, scale: 2, nullable: true),
                    LeaveDays = table.Column<decimal>(type: "numeric(9,2)", precision: 9, scale: 2, nullable: false),
                    LeaveAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    LeaveComponentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Notice = table.Column<int>(type: "integer", nullable: false),
                    NoticeDays = table.Column<decimal>(type: "numeric(9,2)", precision: 9, scale: 2, nullable: false),
                    NoticeAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    NoticeComponentId = table.Column<Guid>(type: "uuid", nullable: true),
                    LinesJson = table.Column<string>(type: "text", nullable: false),
                    IsWithdrawn = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_HR_EmployeeFinalSettlements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_HR_EmployeeFinalSettlements_AppEmployees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "AppEmployees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_HR_EmployeeFinalSettlements_Employee_Month",
                table: "HR_EmployeeFinalSettlements",
                columns: new[] { "TenantId", "EmployeeId", "PayMonth" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"IsWithdrawn\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_HR_EmployeeFinalSettlements_EmployeeId",
                table: "HR_EmployeeFinalSettlements",
                column: "EmployeeId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HR_EmployeeFinalSettlements");

            migrationBuilder.DropColumn(
                name: "FinalPayMonth",
                table: "AppEmployees");
        }
    }
}
