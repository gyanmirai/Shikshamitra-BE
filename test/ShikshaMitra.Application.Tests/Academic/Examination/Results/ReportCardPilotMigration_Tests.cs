using System;
using System.Data;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Metadata;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Migrations;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.Examination.Results;

[Collection(OfflineMigrationCollection.Name)]
public class ReportCardPilotMigration_Tests
{
    [Fact]
    [Trait("Category", "OfflineMigrationModel")]
    public void Report_card_migration_adds_nullable_snapshot_fields_and_matches_the_model() =>
        OfflineMigrationModel.Verify(typeof(ReportCardPilotMigration_Tests), nameof(VerifyMigration));

    private static void VerifyMigration()
    {
        ShikshaMitraEfCoreEntityExtensionMappings.Configure();
        using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=report_cards_model_offline;Username=validation;Password=unused")
            .Options);
        var current = db.GetService<IDesignTimeModel>().Model;
        var snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model, designTime: true);
        var changes = db.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), current.GetRelationalModel());
        var pendingSql = db.GetService<IMigrationsSqlGenerator>().Generate(changes, current);
        changes.ShouldBeEmpty(string.Join(Environment.NewLine, pendingSql.Select(command => command.CommandText)));
        db.Database.HasPendingModelChanges().ShouldBeFalse();

        var script = db.GetService<IMigrator>().GenerateScript("20261211123000_AddPeriodLessonLogs",
            "20261211160000_AddPublishedReportCardSnapshots", MigrationsSqlGenerationOptions.Idempotent);
        foreach (var name in new[] { "ReportCardJson", "ReportCardPublishedAt", "ReportCardPublishedById" })
            script.ShouldContain($"ALTER TABLE \"academic_ExamResultDetails\" ADD \"{name}\"");
        db.Model.FindEntityType(typeof(ExamResultDetail))!.FindProperty(nameof(ExamResultDetail.ReportCardPublishedAt))!
            .IsConcurrencyToken.ShouldBeTrue();
        db.Database.GetDbConnection().State.ShouldBe(ConnectionState.Closed);
    }
}
