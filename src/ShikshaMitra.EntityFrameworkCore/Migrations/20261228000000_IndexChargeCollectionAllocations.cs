using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261228000000_IndexChargeCollectionAllocations")]
public class IndexChargeCollectionAllocations : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateIndex(
			name: "IX_ChargeCollectionRecords_ChargeId",
			table: "Finance_ChargeCollectionRecords",
			column: "ChargeId");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex(
			name: "IX_ChargeCollectionRecords_ChargeId",
			table: "Finance_ChargeCollectionRecords");
	}
}
