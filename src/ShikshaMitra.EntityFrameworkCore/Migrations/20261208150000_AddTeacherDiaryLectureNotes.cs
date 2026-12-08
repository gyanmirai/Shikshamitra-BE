using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261208150000_AddTeacherDiaryLectureNotes")]
public class AddTeacherDiaryLectureNotes : Migration
{
    private const string Table = "academic_TeacherDiaries";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("EvidenceFiles", Table, type: "text", nullable: true);
        migrationBuilder.AddColumn<DateTime>("LectureNotePublishedAt", Table, type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<Guid>("LectureNotePublishedBy", Table, type: "uuid", nullable: true);
        migrationBuilder.AddColumn<DateTime>("LectureNoteDate", Table, type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<string>("LectureNoteTitle", Table, type: "character varying(256)", maxLength: 256, nullable: true);
        migrationBuilder.AddColumn<string>("LectureNoteSummary", Table, type: "character varying(2048)", maxLength: 2048, nullable: true);
        migrationBuilder.AddColumn<string>("LectureNoteFiles", Table, type: "text", nullable: true);
        migrationBuilder.AddColumn<int>("LectureNoteFileCount", Table, type: "integer", nullable: false, defaultValue: 0);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("EvidenceFiles", Table);
        migrationBuilder.DropColumn("LectureNotePublishedAt", Table);
        migrationBuilder.DropColumn("LectureNotePublishedBy", Table);
        migrationBuilder.DropColumn("LectureNoteDate", Table);
        migrationBuilder.DropColumn("LectureNoteTitle", Table);
        migrationBuilder.DropColumn("LectureNoteSummary", Table);
        migrationBuilder.DropColumn("LectureNoteFiles", Table);
        migrationBuilder.DropColumn("LectureNoteFileCount", Table);
    }
}
