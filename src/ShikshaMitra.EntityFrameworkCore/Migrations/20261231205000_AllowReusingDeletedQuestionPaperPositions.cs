using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261231205000_AllowReusingDeletedQuestionPaperPositions")]
public class AllowReusingDeletedQuestionPaperPositions : Migration
{
    private const string Table = "academic_QuestionPaperQuestions";
    private const string PositionIndex = "IX_academic_QuestionPaperQuestions_QuestionPaperId_QuestionPap~";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: PositionIndex, table: Table);
        migrationBuilder.CreateIndex(
            name: PositionIndex,
            table: Table,
            columns: new[] { "QuestionPaperId", "QuestionPaperSectionId", "QuestionNumber" },
            unique: true,
            filter: "NOT \"IsDeleted\"");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: PositionIndex, table: Table);
        // The original constraint can only be restored while all historical positions are unique.
        // PostgreSQL rejects a conflicting rollback atomically; preserve the audited rows.
        migrationBuilder.CreateIndex(
            name: PositionIndex,
            table: Table,
            columns: new[] { "QuestionPaperId", "QuestionPaperSectionId", "QuestionNumber" },
            unique: true);
    }
}
