using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddStaffServiceBook : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CurrentVersionId",
                table: "AppEmployeeDocuments",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AppStaffDocumentVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentSettingId = table.Column<Guid>(type: "uuid", nullable: true),
                    FileName = table.Column<string>(type: "text", nullable: false),
                    ContentType = table.Column<string>(type: "text", nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    BlobName = table.Column<string>(type: "text", nullable: false),
                    RecordedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppStaffDocumentVersions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AppStaffServiceBookEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<int>(type: "integer", nullable: false),
                    EffectiveDate = table.Column<DateOnly>(type: "date", nullable: true),
                    DecisionDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ProbationEndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    HistoricalPeriodStart = table.Column<DateOnly>(type: "date", nullable: true),
                    JoiningDate = table.Column<DateOnly>(type: "date", nullable: true),
                    EmploymentBasis = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    RoleOrPosting = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    NoticeDays = table.Column<int>(type: "integer", nullable: true),
                    Historical = table.Column<bool>(type: "boolean", nullable: false),
                    Authority = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    PaperReference = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: true),
                    DocumentVersionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CorrectsEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    CorrectionReason = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: true),
                    RecordedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppStaffServiceBookEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppStaffServiceBookEntries_AppStaffDocumentVersions_Documen~",
                        column: x => x.DocumentVersionId,
                        principalTable: "AppStaffDocumentVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppStaffDocumentVersions_TenantId_EmployeeId_DocumentId",
                table: "AppStaffDocumentVersions",
                columns: new[] { "TenantId", "EmployeeId", "DocumentId" });

            migrationBuilder.CreateIndex(
                name: "IX_AppStaffServiceBookEntries_CorrectsEntryId",
                table: "AppStaffServiceBookEntries",
                column: "CorrectsEntryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppStaffServiceBookEntries_DocumentVersionId",
                table: "AppStaffServiceBookEntries",
                column: "DocumentVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_AppStaffServiceBookEntries_TenantId_EmployeeId_EffectiveDate",
                table: "AppStaffServiceBookEntries",
                columns: new[] { "TenantId", "EmployeeId", "EffectiveDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppStaffServiceBookEntries");

            migrationBuilder.DropTable(
                name: "AppStaffDocumentVersions");

            migrationBuilder.DropColumn(
                name: "CurrentVersionId",
                table: "AppEmployeeDocuments");
        }
    }
}
