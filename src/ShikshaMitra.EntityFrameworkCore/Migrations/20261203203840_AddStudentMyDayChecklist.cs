using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddStudentMyDayChecklist : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppStudentMyDayAcknowledgements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    StudentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreparationDate = table.Column<DateOnly>(type: "date", nullable: false),
                    TaskType = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    TaskId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IsAcknowledged = table.Column<bool>(type: "boolean", nullable: false),
                    CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastModifierId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppStudentMyDayAcknowledgements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppStudentMyDayAcknowledgements_AppStudents_StudentId",
                        column: x => x.StudentId,
                        principalTable: "AppStudents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AppStudentMyDayNotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    StudentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreparationDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastModifierId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    DeleterId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletionTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppStudentMyDayNotes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppStudentMyDayNotes_AppStudents_StudentId",
                        column: x => x.StudentId,
                        principalTable: "AppStudents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppStudentMyDayAcknowledgements_StudentId",
                table: "AppStudentMyDayAcknowledgements",
                column: "StudentId");

            migrationBuilder.CreateIndex(
                name: "IX_AppStudentMyDayAcknowledgements_TenantId_StudentId_Preparat~",
                table: "AppStudentMyDayAcknowledgements",
                columns: new[] { "TenantId", "StudentId", "PreparationDate", "TaskType", "TaskId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppStudentMyDayNotes_StudentId",
                table: "AppStudentMyDayNotes",
                column: "StudentId");

            migrationBuilder.CreateIndex(
                name: "IX_AppStudentMyDayNotes_TenantId_StudentId_PreparationDate",
                table: "AppStudentMyDayNotes",
                columns: new[] { "TenantId", "StudentId", "PreparationDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppStudentMyDayAcknowledgements");

            migrationBuilder.DropTable(
                name: "AppStudentMyDayNotes");
        }
    }
}
