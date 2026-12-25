using System;
using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Metadata;
using ShikshaMitra.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.Examination.Exams;

public sealed class ExamMarksSubmitterMigration_Tests
{
	[Fact]
	[Trait("Category", "OfflineMigrationModel")]
	public void Marks_submitter_migration_matches_the_model_and_preserves_existing_workflows()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql("Host=127.0.0.1;Port=1;Database=exam_marks_model_offline;Username=validation;Password=unused")
			.Options);
		var current = db.GetService<IDesignTimeModel>().Model;
		var snapshot = db.GetService<IModelRuntimeInitializer>()
			.Initialize(db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model, designTime: true);
		var differences = db.GetService<IMigrationsModelDiffer>()
			.GetDifferences(snapshot.GetRelationalModel(), current.GetRelationalModel());
		var pendingSql = db.GetService<IMigrationsSqlGenerator>().Generate(differences, current);
		pendingSql.ShouldNotContain(command => command.CommandText.Contains("SubmittedByUserId", StringComparison.Ordinal));
		var script = db.GetService<IMigrator>().GenerateScript("20261223080725_ProtectEmployeeDataAndScopePayrollMonths",
			"20261224124500_TrackExamMarksSubmitter", MigrationsSqlGenerationOptions.Idempotent);
		script.ShouldContain("ALTER TABLE \"academic_ExamMarksWorkflowStates\" ADD \"SubmittedByUserId\" uuid;");
		db.GetService<IMigrator>()
			.GenerateScript("20261224124500_TrackExamMarksSubmitter", "20261223080725_ProtectEmployeeDataAndScopePayrollMonths")
			.ShouldContain("ALTER TABLE \"academic_ExamMarksWorkflowStates\" DROP COLUMN \"SubmittedByUserId\";");
		db.Database.GetDbConnection().State.ShouldBe(ConnectionState.Closed);
	}
}
