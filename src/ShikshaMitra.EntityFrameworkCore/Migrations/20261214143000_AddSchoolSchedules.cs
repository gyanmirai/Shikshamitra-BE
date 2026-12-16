using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ShikshaMitra.EntityFrameworkCore.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261214143000_AddSchoolSchedules")]
public partial class AddSchoolSchedules : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "SchoolSchedules",
			columns: table => new
			{
				Id = table.Column<Guid>(type: "uuid", nullable: false),
				TenantId = table.Column<Guid>(type: "uuid", nullable: true),
				AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
				OrganizerId = table.Column<Guid>(type: "uuid", nullable: false),
				CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
				Version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
				Scheduled = table.Column<bool>(type: "boolean", nullable: false),
				InviteeUserIds = table.Column<Guid[]>(type: "uuid[]", nullable: false),
				CoOrganizerIds = table.Column<Guid[]>(type: "uuid[]", nullable: false),
				Details = table.Column<string>(type: "jsonb", nullable: false)
			},
			constraints: table => table.PrimaryKey("PK_SchoolSchedules", item => item.Id));
		migrationBuilder.CreateIndex("IX_SchoolSchedules_TenantId_AcademicYearId_CreatedAt", "SchoolSchedules",
			new[] { "TenantId", "AcademicYearId", "CreatedAt" });
	}

	protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("SchoolSchedules");
}
