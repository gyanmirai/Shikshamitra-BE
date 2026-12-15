using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261208154500_PreserveBankAccountRegisterDisplayLabels")]
public class PreserveBankAccountRegisterDisplayLabels : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<string>("BankDisplayLabel", "Finance_Transactions",
			type: "character varying(500)", maxLength: 500, nullable: true);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropColumn("BankDisplayLabel", "Finance_Transactions");
	}
}
