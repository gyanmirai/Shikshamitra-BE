using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261224124500_TrackExamMarksSubmitter")]
public class TrackExamMarksSubmitter : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder) =>
		migrationBuilder.AddColumn<Guid>(
			name: "SubmittedByUserId",
			table: "academic_ExamMarksWorkflowStates",
			type: "uuid",
			nullable: true);

	protected override void Down(MigrationBuilder migrationBuilder) =>
		migrationBuilder.DropColumn(name: "SubmittedByUserId", table: "academic_ExamMarksWorkflowStates");
}
