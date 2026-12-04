using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261204100000_AddStudentCertificateDesignTemplates")]
public class AddStudentCertificateDesignTemplates : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "AppStudentCertificateDesignTemplates",
			columns: table => new
			{
				Id = table.Column<Guid>(type: "uuid", nullable: false),
				TenantId = table.Column<Guid>(type: "uuid", nullable: false),
				CertificateType = table.Column<int>(type: "integer", nullable: false),
				Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
				NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
				DraftId = table.Column<Guid>(type: "uuid", nullable: true),
				DraftDesignJson = table.Column<string>(type: "jsonb", nullable: true),
				PublishedRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
				PublishedVersion = table.Column<int>(type: "integer", nullable: true),
				IsDefault = table.Column<bool>(type: "boolean", nullable: false),
				IsArchived = table.Column<bool>(type: "boolean", nullable: false),
				ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
				ExtraProperties = table.Column<string>(type: "text", nullable: false),
				CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
				CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
				LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
				LastModifierId = table.Column<Guid>(type: "uuid", nullable: true)
			},
			constraints: table => table.PrimaryKey("PK_AppStudentCertificateDesignTemplates", row => row.Id));

		migrationBuilder.CreateTable(
			name: "AppStudentCertificateDesignRevisions",
			columns: table => new
			{
				Id = table.Column<Guid>(type: "uuid", nullable: false),
				TenantId = table.Column<Guid>(type: "uuid", nullable: false),
				TemplateId = table.Column<Guid>(type: "uuid", nullable: false),
				Version = table.Column<int>(type: "integer", nullable: false),
				Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
				DesignJson = table.Column<string>(type: "jsonb", nullable: false),
				CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
				CreatorId = table.Column<Guid>(type: "uuid", nullable: true)
			},
			constraints: table =>
			{
				table.PrimaryKey("PK_AppStudentCertificateDesignRevisions", row => row.Id);
				table.ForeignKey(
					name: "FK_CertificateDesignRevision_Template",
					column: row => row.TemplateId,
					principalTable: "AppStudentCertificateDesignTemplates",
					principalColumn: "Id",
					onDelete: ReferentialAction.Restrict);
			});

		migrationBuilder.CreateIndex(
			name: "UX_CertificateDesignTemplate_Tenant_Type_Name",
			table: "AppStudentCertificateDesignTemplates",
			columns: new[] { "TenantId", "CertificateType", "NormalizedName" },
			unique: true);
		migrationBuilder.CreateIndex(
			name: "UX_CertificateDesignTemplate_Tenant_Type_Default",
			table: "AppStudentCertificateDesignTemplates",
			columns: new[] { "TenantId", "CertificateType" },
			unique: true,
			filter: "\"IsDefault\" = true");
		migrationBuilder.CreateIndex(
			name: "UX_CertificateDesignRevision_Template_Version",
			table: "AppStudentCertificateDesignRevisions",
			columns: new[] { "TemplateId", "Version" },
			unique: true);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropTable(name: "AppStudentCertificateDesignRevisions");
		migrationBuilder.DropTable(name: "AppStudentCertificateDesignTemplates");
	}
}
