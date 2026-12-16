using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261211123000_AddPeriodLessonLogs")]
public class AddPeriodLessonLogs : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "academic_PeriodLessonLogs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
                AcademicMediumId = table.Column<Guid>(type: "uuid", nullable: false),
                StandardId = table.Column<Guid>(type: "uuid", nullable: false),
                DivisionId = table.Column<Guid>(type: "uuid", nullable: false),
                TeacherId = table.Column<Guid>(type: "uuid", nullable: false),
                SchoolDate = table.Column<DateOnly>(type: "date", nullable: false),
                TimetableId = table.Column<Guid>(type: "uuid", nullable: false),
                SlotId = table.Column<Guid>(type: "uuid", nullable: false),
                SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                ScheduledTeacherKey = table.Column<Guid>(type: "uuid", nullable: false),
                PeriodStartUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                PeriodEndUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                IsSubstitution = table.Column<bool>(type: "boolean", nullable: false),
                ClassConducted = table.Column<bool>(type: "boolean", nullable: false),
                TopicCovered = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                MissedReason = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                Notes = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
                ExtraProperties = table.Column<string>(type: "text", nullable: false),
                ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_academic_PeriodLessonLogs", row => row.Id));

        migrationBuilder.CreateIndex(name: "UX_PeriodLessonLogs_Period", table: "academic_PeriodLessonLogs",
            columns: ["TenantId", "SchoolDate", "TimetableId", "SlotId", "SubjectId", "ScheduledTeacherKey"],
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "academic_PeriodLessonLogs");
    }
}
