using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261228103000_IndexFeeSettingsReferences")]
public class IndexFeeSettingsReferences : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateIndex(
			name: "IX_DueFees_FeeHead_Tenant",
			table: "Finance_DueFees",
			columns: new[] { "FeeHeadId", "TenantId" });

		migrationBuilder.CreateIndex(
			name: "IX_FeeStructureDetails_PaymentTerm_Tenant",
			table: "Finance_FeeStructureDetails",
			columns: new[] { "PaymentTermId", "TenantId" });
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex(
			name: "IX_FeeStructureDetails_PaymentTerm_Tenant",
			table: "Finance_FeeStructureDetails");

		migrationBuilder.DropIndex(
			name: "IX_DueFees_FeeHead_Tenant",
			table: "Finance_DueFees");
	}
}
