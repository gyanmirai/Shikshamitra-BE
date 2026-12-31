using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261228010000_IndexConcessionRequestReads")]
public class IndexConcessionRequestReads : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateIndex(
			name: "IX_ConcessionRequests_Worklist",
			table: "Finance_ConcessionRequests",
			columns: new[] { "TenantId", "AcademicYearId", "BoardId", "EducationMediumId", "CreationTime", "Id" },
			descending: new[] { false, false, false, false, true, false });

		migrationBuilder.CreateIndex(
			name: "IX_ConcessionRequests_StudentHistory",
			table: "Finance_ConcessionRequests",
			columns: new[] { "TenantId", "StudentId", "AcademicYearId", "CreationTime", "Id" },
			descending: new[] { false, false, false, true, false });
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex("IX_ConcessionRequests_Worklist", "Finance_ConcessionRequests");
		migrationBuilder.DropIndex("IX_ConcessionRequests_StudentHistory", "Finance_ConcessionRequests");
	}
}
