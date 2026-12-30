using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261228010000_IndexRefundAllocationCommitments")]
public class IndexRefundAllocationCommitments : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateIndex(
			name: "IX_FeeRefundLines_SourceAllocationId",
			table: "Finance_FeeRefundLines",
			column: "SourceAllocationId");
		migrationBuilder.CreateIndex(
			name: "IX_FeeRefundReservations_SourceAllocation_Status",
			table: "Finance_FeeRefundReservations",
			columns: new[] { "SourceAllocationId", "Status" });
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex(
			name: "IX_FeeRefundReservations_SourceAllocation_Status",
			table: "Finance_FeeRefundReservations");
		migrationBuilder.DropIndex(
			name: "IX_FeeRefundLines_SourceAllocationId",
			table: "Finance_FeeRefundLines");
	}
}
