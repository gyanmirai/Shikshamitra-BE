using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261201095500_AddAdmissionAssessmentSlotTemplates")]
public class AddAdmissionAssessmentSlotTemplates : Migration
{
	private const string Templates = "AppAdmissionAssessmentSlotTemplates";
	private const string Sessions = "AppAdmissionAssessmentSessions";
	private const string SessionIndex = "IX_AssessmentSessions_Slot_Room_Start";
	private const string TemplateIndex = "IX_AssessmentSlotTemplates_Tenant_Start_Name";
	private const string SessionTemplateIndex = "IX_AppAdmissionAssessmentSessions_SlotTemplateId";
	private const string SessionTemplateForeignKey = "FK_AssessmentSessions_SlotTemplates_SlotTemplateId";

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(Templates, table => new
		{
			Id = table.Column<Guid>("uuid", nullable: false),
			TenantId = table.Column<Guid>("uuid", nullable: true),
			Name = table.Column<string>("character varying(128)", maxLength: 128, nullable: false),
			AssessmentType = table.Column<string>("character varying(24)", maxLength: 24, nullable: false),
			StartsAt = table.Column<TimeOnly>("time without time zone", nullable: false),
			EndsAt = table.Column<TimeOnly>("time without time zone", nullable: false),
			ExtraProperties = table.Column<string>("text", nullable: false),
			ConcurrencyStamp = table.Column<string>("character varying(40)", maxLength: 40, nullable: false),
			CreationTime = table.Column<DateTime>("timestamp with time zone", nullable: false),
			CreatorId = table.Column<Guid>("uuid", nullable: true),
			LastModificationTime = table.Column<DateTime>("timestamp with time zone", nullable: true),
			LastModifierId = table.Column<Guid>("uuid", nullable: true),
			IsDeleted = table.Column<bool>("boolean", nullable: false, defaultValue: false),
			DeleterId = table.Column<Guid>("uuid", nullable: true),
			DeletionTime = table.Column<DateTime>("timestamp with time zone", nullable: true),
		}, constraints: table => table.PrimaryKey("PK_" + Templates, item => item.Id));

		migrationBuilder.AddColumn<Guid>("SlotTemplateId", Sessions, "uuid", nullable: true);
		migrationBuilder.CreateIndex(SessionIndex, Sessions, ["TenantId", "SlotTemplateId", "RoomId", "StartsAt"]);
		migrationBuilder.CreateIndex(SessionTemplateIndex, Sessions, "SlotTemplateId");
		migrationBuilder.CreateIndex(TemplateIndex, Templates, ["TenantId", "StartsAt", "Name"]);
		migrationBuilder.AddForeignKey(
			name: SessionTemplateForeignKey,
			table: Sessions,
			column: "SlotTemplateId",
			principalTable: Templates,
			principalColumn: "Id",
			onDelete: ReferentialAction.Restrict);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropForeignKey(SessionTemplateForeignKey, Sessions);
		migrationBuilder.DropIndex(SessionIndex, Sessions);
		migrationBuilder.DropIndex(SessionTemplateIndex, Sessions);
		migrationBuilder.DropColumn("SlotTemplateId", Sessions);
		migrationBuilder.DropTable(Templates);
	}
}
