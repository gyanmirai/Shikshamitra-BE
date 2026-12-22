using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261222110119_AllowReaddingEmployeeFamilyContacts")]
public class AllowReaddingEmployeeFamilyContacts : Migration
{
	private const string Table = "AppEmployeeFamilyMembers";
	private const string Index = "IX_EmployeeFamilyMembers_EmployeeId_RelationType_Unique";

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex(Index, Table);
		migrationBuilder.CreateIndex(Index, Table, new[] { "EmployeeId", "RelationType" },
			unique: true, filter: "\"IsDeleted\" = false");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex(Index, Table);
		migrationBuilder.CreateIndex(Index, Table, new[] { "EmployeeId", "RelationType" }, unique: true);
	}
}
