using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261128080000_AddDefaultBankAccount")]
public class AddDefaultBankAccount : Migration
{
	private const string Table = "Finance_BankAccounts";
	private const string TenantIndex = "IX_Finance_BankAccounts_TenantDefault";
	private const string HostIndex = "IX_Finance_BankAccounts_HostDefault";

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<bool>("IsDefault", Table, "boolean",
			schema: ShikshaMitraConsts.DbSchema, nullable: false, defaultValue: false);
		migrationBuilder.CreateIndex(TenantIndex, Table, ["TenantId", "AcademicYearId"],
			schema: ShikshaMitraConsts.DbSchema, unique: true,
			filter: "\"TenantId\" IS NOT NULL AND \"IsDeleted\" = false AND \"IsDefault\" = true");
		migrationBuilder.CreateIndex(HostIndex, Table, "AcademicYearId",
			schema: ShikshaMitraConsts.DbSchema, unique: true,
			filter: "\"TenantId\" IS NULL AND \"IsDeleted\" = false AND \"IsDefault\" = true");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex(TenantIndex, Table, ShikshaMitraConsts.DbSchema);
		migrationBuilder.DropIndex(HostIndex, Table, ShikshaMitraConsts.DbSchema);
		migrationBuilder.DropColumn("IsDefault", Table, ShikshaMitraConsts.DbSchema);
	}
}
