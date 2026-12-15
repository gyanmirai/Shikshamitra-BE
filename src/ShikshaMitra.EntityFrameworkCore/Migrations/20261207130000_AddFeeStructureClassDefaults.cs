using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261207130000_AddFeeStructureClassDefaults")]
public class AddFeeStructureClassDefaults : Migration
{
	private const string Table = "Finance_FeeStructureClassDefaults";

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: Table,
			schema: ShikshaMitraConsts.DbSchema,
			columns: table => new
			{
				Id = table.Column<Guid>(type: "uuid", nullable: false),
				TenantId = table.Column<Guid>(type: "uuid", nullable: true),
				FeeStructureId = table.Column<Guid>(type: "uuid", nullable: true),
				ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
				ExtraProperties = table.Column<string>(type: "text", nullable: false),
				CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
				CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
				LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
				LastModifierId = table.Column<Guid>(type: "uuid", nullable: true)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_Finance_FeeStructureClassDefaults", row => row.Id);
				table.ForeignKey(
					name: "FK_Finance_FeeStructureClassDefaults_academic_Standards_Id",
					column: row => row.Id,
					principalSchema: ShikshaMitraConsts.DbSchema,
					principalTable: "academic_Standards",
					principalColumn: "Id",
					onDelete: ReferentialAction.Cascade);
				table.ForeignKey(
					name: "FK_FeeStructureClassDefault_FeeStructure",
					column: row => row.FeeStructureId,
					principalSchema: ShikshaMitraConsts.DbSchema,
					principalTable: "Finance_FeeStructures",
					principalColumn: "Id",
					onDelete: ReferentialAction.Restrict);
			});
		migrationBuilder.CreateIndex(
			name: "IX_Finance_FeeStructureClassDefaults_FeeStructureId",
			table: Table,
			column: "FeeStructureId",
			schema: ShikshaMitraConsts.DbSchema);
	}

	protected override void Down(MigrationBuilder migrationBuilder) =>
		migrationBuilder.DropTable(Table, schema: ShikshaMitraConsts.DbSchema);
}
