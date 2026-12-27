using System;
using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Migrations;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.Curriculum;

[Collection(OfflineMigrationCollection.Name)]
public class PeriodLessonLogMigration_Tests
{
    [Fact]
    [Trait("Category", "OfflineMigrationModel")]
    public void Migration_matches_the_model_and_creates_the_period_uniqueness_constraint() =>
        OfflineMigrationModel.Verify(typeof(PeriodLessonLogMigration_Tests), nameof(VerifyMigration));

    private static void VerifyMigration()
    {
        ShikshaMitraEfCoreEntityExtensionMappings.Configure();
        using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=lesson_log_model_offline;Username=validation;Password=unused")
            .Options);
        db.Database.HasPendingModelChanges().ShouldBeFalse();

        var script = db.GetService<IMigrator>().GenerateScript(
            "20261208154500_PreserveBankAccountRegisterDisplayLabels",
            "20261211123000_AddPeriodLessonLogs", MigrationsSqlGenerationOptions.Idempotent);
        script.ShouldContain("CREATE TABLE \"academic_PeriodLessonLogs\"");
        script.ShouldContain("CREATE UNIQUE INDEX \"UX_PeriodLessonLogs_Period\" ON \"academic_PeriodLessonLogs\" (\"TenantId\", \"SchoolDate\", \"TimetableId\", \"SlotId\", \"SubjectId\", \"ScheduledTeacherKey\")");
        db.Database.GetDbConnection().State.ShouldBe(ConnectionState.Closed);
    }
}
