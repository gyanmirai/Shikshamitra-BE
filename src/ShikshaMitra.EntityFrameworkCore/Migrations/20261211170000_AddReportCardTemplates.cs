using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261211170000_AddReportCardTemplates")]
public class AddReportCardTemplates : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "academic_ReportCardTemplates",
			columns: table => new
			{
				Id = table.Column<Guid>(type: "uuid", nullable: false),
				TenantId = table.Column<Guid>(type: "uuid", nullable: false),
				StandardId = table.Column<Guid>(type: "uuid", nullable: false),
				DraftJson = table.Column<string>(type: "jsonb", nullable: false),
				ActiveRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
				HasUnactivatedChanges = table.Column<bool>(type: "boolean", nullable: false),
				ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
				ExtraProperties = table.Column<string>(type: "text", nullable: false),
				CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
				CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
				LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
				LastModifierId = table.Column<Guid>(type: "uuid", nullable: true)
			},
			constraints: table => table.PrimaryKey("PK_academic_ReportCardTemplates", item => item.Id));

		migrationBuilder.CreateTable(
			name: "academic_ReportCardTemplateRevisions",
			columns: table => new
			{
				Id = table.Column<Guid>(type: "uuid", nullable: false),
				TenantId = table.Column<Guid>(type: "uuid", nullable: false),
				TemplateId = table.Column<Guid>(type: "uuid", nullable: false),
				Number = table.Column<int>(type: "integer", nullable: false),
				GroupsJson = table.Column<string>(type: "jsonb", nullable: false),
				SourceDraftStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
				ActivatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
				ActivatedById = table.Column<Guid>(type: "uuid", nullable: false)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_academic_ReportCardTemplateRevisions", item => item.Id);
				table.ForeignKey("FK_ReportCardTemplateRevisions_TemplateId", item => item.TemplateId,
					"academic_ReportCardTemplates", "Id", onDelete: ReferentialAction.Restrict);
			});

		migrationBuilder.CreateIndex(name: "IX_ReportCardTemplates_TenantId_StandardId", table: "academic_ReportCardTemplates",
			columns: new[] { "TenantId", "StandardId" }, unique: true);
		migrationBuilder.CreateIndex(name: "IX_ReportCardTemplateRevisions_TemplateId_Number", table: "academic_ReportCardTemplateRevisions",
			columns: new[] { "TemplateId", "Number" }, unique: true);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropTable("academic_ReportCardTemplateRevisions");
		migrationBuilder.DropTable("academic_ReportCardTemplates");
	}
}
