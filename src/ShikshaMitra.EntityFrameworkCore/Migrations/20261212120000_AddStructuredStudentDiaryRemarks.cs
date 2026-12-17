using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261212120000_AddStructuredStudentDiaryRemarks")]
public partial class AddStructuredStudentDiaryRemarks : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<DateOnly>(name: "IncidentDate", table: "AppStudentDiaryRemarks", type: "date", nullable: true);
		migrationBuilder.AddColumn<Guid>(name: "CategoryId", table: "AppStudentDiaryRemarks", type: "uuid", nullable: true);
		migrationBuilder.AddColumn<string>(name: "CategoryLabel", table: "AppStudentDiaryRemarks", type: "character varying(80)", maxLength: 80, nullable: true);
		migrationBuilder.AddColumn<string>(name: "Title", table: "AppStudentDiaryRemarks", type: "character varying(160)", maxLength: 160, nullable: true);
		migrationBuilder.AddColumn<string>(name: "NextStep", table: "AppStudentDiaryRemarks", type: "character varying(1000)", maxLength: 1000, nullable: true);
		migrationBuilder.AddColumn<bool>(name: "IsSent", table: "AppStudentDiaryRemarks", type: "boolean", nullable: false, defaultValue: true);
		migrationBuilder.AddColumn<Guid>(name: "RecipientUserId", table: "AppStudentDiaryRemarks", type: "uuid", nullable: true);

		migrationBuilder.CreateTable(name: "AppStudentDiaryRemarkCategories", columns: table => new
		{
			Id = table.Column<Guid>(type: "uuid", nullable: false), TenantId = table.Column<Guid>(type: "uuid", nullable: true),
			Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false), IsArchived = table.Column<bool>(type: "boolean", nullable: false), SortOrder = table.Column<int>(type: "integer", nullable: false),
			ExtraProperties = table.Column<string>(type: "text", nullable: false), ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
			CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false), CreatorId = table.Column<Guid>(type: "uuid", nullable: true), LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true), LastModifierId = table.Column<Guid>(type: "uuid", nullable: true), IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false), DeleterId = table.Column<Guid>(type: "uuid", nullable: true), DeletionTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
		}, constraints: table => table.PrimaryKey("PK_AppStudentDiaryRemarkCategories", x => x.Id));
		migrationBuilder.CreateIndex("IX_AppStudentDiaryRemarkCategories_TenantId_Name", "AppStudentDiaryRemarkCategories", new[] { "TenantId", "Name" }, unique: true);

		migrationBuilder.CreateTable(name: "AppStudentDiaryEmployeeAccess", columns: table => new
		{
			Id = table.Column<Guid>(type: "uuid", nullable: false), TenantId = table.Column<Guid>(type: "uuid", nullable: true), UserId = table.Column<Guid>(type: "uuid", nullable: false),
			CanView = table.Column<bool>(type: "boolean", nullable: true), CanCreateDraft = table.Column<bool>(type: "boolean", nullable: true), CanSend = table.Column<bool>(type: "boolean", nullable: true), CanEditOwn = table.Column<bool>(type: "boolean", nullable: true), CanWithdraw = table.Column<bool>(type: "boolean", nullable: true), CanManageCategories = table.Column<bool>(type: "boolean", nullable: true),
			ExtraProperties = table.Column<string>(type: "text", nullable: false), ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
			CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false), CreatorId = table.Column<Guid>(type: "uuid", nullable: true), LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true), LastModifierId = table.Column<Guid>(type: "uuid", nullable: true), IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false), DeleterId = table.Column<Guid>(type: "uuid", nullable: true), DeletionTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
		}, constraints: table => table.PrimaryKey("PK_AppStudentDiaryEmployeeAccess", x => x.Id));
		migrationBuilder.CreateIndex("IX_AppStudentDiaryEmployeeAccess_TenantId_UserId", "AppStudentDiaryEmployeeAccess", new[] { "TenantId", "UserId" }, unique: true);

		migrationBuilder.CreateTable(name: "AppStudentDiaryRemarkEvents", columns: table => new
		{
			Id = table.Column<Guid>(type: "uuid", nullable: false), TenantId = table.Column<Guid>(type: "uuid", nullable: true), RemarkId = table.Column<Guid>(type: "uuid", nullable: false), ActorUserId = table.Column<Guid>(type: "uuid", nullable: true), OccurredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false), Action = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false), Details = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
		}, constraints: table => table.PrimaryKey("PK_AppStudentDiaryRemarkEvents", x => x.Id));
		migrationBuilder.CreateIndex("IX_AppStudentDiaryRemarkEvents_TenantId_RemarkId_OccurredAt", "AppStudentDiaryRemarkEvents", new[] { "TenantId", "RemarkId", "OccurredAt" });
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropTable("AppStudentDiaryRemarkEvents");
		migrationBuilder.DropTable("AppStudentDiaryEmployeeAccess");
		migrationBuilder.DropTable("AppStudentDiaryRemarkCategories");
		migrationBuilder.DropColumn("IncidentDate", "AppStudentDiaryRemarks");
		migrationBuilder.DropColumn("CategoryId", "AppStudentDiaryRemarks");
		migrationBuilder.DropColumn("CategoryLabel", "AppStudentDiaryRemarks");
		migrationBuilder.DropColumn("Title", "AppStudentDiaryRemarks");
		migrationBuilder.DropColumn("NextStep", "AppStudentDiaryRemarks");
		migrationBuilder.DropColumn("IsSent", "AppStudentDiaryRemarks");
		migrationBuilder.DropColumn("RecipientUserId", "AppStudentDiaryRemarks");
	}
}
