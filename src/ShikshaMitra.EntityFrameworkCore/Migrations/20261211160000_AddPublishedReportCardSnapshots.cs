using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261211160000_AddPublishedReportCardSnapshots")]
public class AddPublishedReportCardSnapshots : Migration
{
    private const string Table = "academic_ExamResultDetails";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("ReportCardJson", Table, type: "text", nullable: true);
        migrationBuilder.AddColumn<DateTime>("ReportCardPublishedAt", Table, type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<Guid>("ReportCardPublishedById", Table, type: "uuid", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("ReportCardJson", Table);
        migrationBuilder.DropColumn("ReportCardPublishedAt", Table);
        migrationBuilder.DropColumn("ReportCardPublishedById", Table);
    }
}
