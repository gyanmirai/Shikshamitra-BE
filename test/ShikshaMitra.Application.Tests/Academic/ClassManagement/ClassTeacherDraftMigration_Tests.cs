using System;
using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.ClassManagement.ClassTeacherAssignment;

public sealed class ClassTeacherDraftMigration_Tests
{
	[Fact]
	[Trait("Category", "OfflineMigrationModel")]
	public void Draft_fields_match_snapshot_and_preserve_existing_assignments()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql("Host=127.0.0.1;Port=1;Database=class_teacher_model_offline;Username=validation;Password=unused")
			.Options);
		var current = db.GetService<IDesignTimeModel>().Model;
		var snapshot = db.GetService<IModelRuntimeInitializer>()
			.Initialize(db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model, designTime: true);
		var changes = db.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), current.GetRelationalModel());
		var sql = db.GetService<IMigrationsSqlGenerator>().Generate(changes, current);
		sql.ShouldNotContain(command => command.CommandText.Contains("DraftTeacherId", StringComparison.Ordinal) ||
			command.CommandText.Contains("HasDraftChange", StringComparison.Ordinal));
		var script = db.GetService<IMigrator>().GenerateScript("20261224124500_TrackExamMarksSubmitter",
			"20261224140000_PreserveConfirmedClassTeacherDrafts");
		script.ShouldContain("ALTER TABLE \"academic_ClassTeachers\" ADD \"DraftTeacherId\" uuid;");
		script.ShouldContain("ALTER TABLE \"academic_ClassTeachers\" ADD \"HasDraftChange\" boolean NOT NULL DEFAULT FALSE;");
		db.Database.GetDbConnection().State.ShouldBe(ConnectionState.Closed);
	}
}
