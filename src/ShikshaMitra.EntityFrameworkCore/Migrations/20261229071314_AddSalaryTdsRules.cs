using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddSalaryTdsRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "HR_SalaryTdsRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TaxYear = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    ScheduleJson = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HR_SalaryTdsRules", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "HR_SalaryTdsRules",
                columns: new[] { "Id", "EffectiveFrom", "ScheduleJson", "TaxYear", "Version" },
                values: new object[] { new Guid("b78d3634-1073-48e8-ab9f-a417ae5f0101"), new DateOnly(2026, 4, 1), "{\"StandardDeduction\":75000,\"RebateThreshold\":1200000,\"CessRate\":0.04,\"MaximumAnnualSalary\":5075000,\"Bands\":[{\"From\":0,\"Rate\":0},{\"From\":400000,\"Rate\":0.05},{\"From\":800000,\"Rate\":0.10},{\"From\":1200000,\"Rate\":0.15},{\"From\":1600000,\"Rate\":0.20},{\"From\":2000000,\"Rate\":0.25},{\"From\":2400000,\"Rate\":0.30}]}", 2026, 1 });

            migrationBuilder.CreateIndex(
                name: "IX_HR_SalaryTdsRules_TaxYear_Version",
                table: "HR_SalaryTdsRules",
                columns: new[] { "TaxYear", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HR_SalaryTdsRules");
        }
    }
}
