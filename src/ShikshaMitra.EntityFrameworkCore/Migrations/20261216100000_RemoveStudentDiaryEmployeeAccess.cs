using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261216100000_RemoveStudentDiaryEmployeeAccess")]
public partial class RemoveStudentDiaryEmployeeAccess : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropTable(name: "AppStudentDiaryEmployeeAccess");
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "AppStudentDiaryEmployeeAccess",
			columns: table => new
			{
				Id = table.Column<Guid>(type: "uuid", nullable: false),
				TenantId = table.Column<Guid>(type: "uuid", nullable: true),
				UserId = table.Column<Guid>(type: "uuid", nullable: false),
				CanView = table.Column<bool>(type: "boolean", nullable: true),
				CanCreateDraft = table.Column<bool>(type: "boolean", nullable: true),
				CanSend = table.Column<bool>(type: "boolean", nullable: true),
				CanEditOwn = table.Column<bool>(type: "boolean", nullable: true),
				CanWithdraw = table.Column<bool>(type: "boolean", nullable: true),
				CanManageCategories = table.Column<bool>(type: "boolean", nullable: true),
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
			constraints: table => table.PrimaryKey("PK_AppStudentDiaryEmployeeAccess", x => x.Id));
		migrationBuilder.CreateIndex(
			name: "IX_AppStudentDiaryEmployeeAccess_TenantId_UserId",
			table: "AppStudentDiaryEmployeeAccess",
			columns: new[] { "TenantId", "UserId" },
			unique: true);
	}
}
