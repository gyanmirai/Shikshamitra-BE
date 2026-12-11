using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261211100000_AddStudentDiaryRemarks")]
public partial class AddStudentDiaryRemarks : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "AppStudentDiaryRemarks",
			columns: table => new
			{
				Id = table.Column<Guid>(type: "uuid", nullable: false),
				TenantId = table.Column<Guid>(type: "uuid", nullable: true),
				StudentId = table.Column<Guid>(type: "uuid", nullable: false),
				AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
				StandardId = table.Column<Guid>(type: "uuid", nullable: false),
				DivisionId = table.Column<Guid>(type: "uuid", nullable: true),
				SubjectId = table.Column<Guid>(type: "uuid", nullable: true),
				Text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
				IsWithdrawn = table.Column<bool>(type: "boolean", nullable: false),
				ReplacementRemarkId = table.Column<Guid>(type: "uuid", nullable: true),
				AcknowledgedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
				AcknowledgedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
				ParentCommentByUserId = table.Column<Guid>(type: "uuid", nullable: true),
				ParentComment = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
				ParentCommentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
			constraints: table => table.PrimaryKey("PK_AppStudentDiaryRemarks", x => x.Id));

		migrationBuilder.CreateIndex("IX_AppStudentDiaryRemarks_TenantId_StudentId_CreationTime", "AppStudentDiaryRemarks", new[] { "TenantId", "StudentId", "CreationTime" });
		migrationBuilder.CreateIndex("IX_AppStudentDiaryRemarks_TenantId_AcademicYearId_StandardId_DivisionId", "AppStudentDiaryRemarks", new[] { "TenantId", "AcademicYearId", "StandardId", "DivisionId" });
	}

	protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("AppStudentDiaryRemarks");
}
