using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore;

public class MigrationHistoryPreservation_Tests
{
	[Fact]
	public void Every_active_source_migration_remains_discoverable()
	{
		var root = FindRepositoryRoot();
		var migrationDirectory = Path.Combine(root, "src", "ShikshaMitra.EntityFrameworkCore", "Migrations");
		var ids = Directory.EnumerateFiles(migrationDirectory, "*.cs")
			.Where(file => Path.GetFileName(file) != "20260909160000_AddFeeStructureRevisions.cs")
			.SelectMany(file => Regex.Matches(File.ReadAllText(file), "\\bMigration\\(\\\"([^\\\"]+)\\\"\\)")
				.Cast<Match>().Select(match => match.Groups[1].Value))
			.OrderBy(id => id, StringComparer.Ordinal).ToArray();
		Assert.NotEmpty(ids);
		Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
		using var db = CreateContext();
		var discovered = db.GetService<IMigrationsAssembly>().Migrations.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();
		Assert.Equal(ids, discovered);
	}

	[Fact]
	public void Historical_migrations_generate_upgrade_and_downgrade_scripts_offline()
	{
		using var db = CreateContext();
		var migrator = db.GetService<IMigrator>();
		const string from = "20260916050346_PrefixAcademicTables";
		const string to = "20260916080050_NormalizeAcademicTableNames";
		var upgrade = migrator.GenerateScript(from, to);
		var downgrade = migrator.GenerateScript(to, from);
		Assert.Contains("academic_Academic", upgrade);
		Assert.Contains("academic_Academic", downgrade);
		Assert.Contains(to, upgrade);
		Assert.Contains(to, downgrade);
		Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
	}

	[Fact]
	public void Assessment_slot_migration_generates_additive_scripts_offline()
	{
		using var db = CreateContext();
		const string current = "20261201095500_AddAdmissionAssessmentSlotTemplates";
		var migrations = db.GetService<IMigrationsAssembly>().Migrations;
		Assert.Contains(current, migrations.Keys);
		var previous = migrations.Keys.Where(id => string.CompareOrdinal(id, current) < 0).Max();
		var migrator = db.GetService<IMigrator>();
		var upgrade = migrator.GenerateScript(previous, current);
		var downgrade = migrator.GenerateScript(current, previous);
		Assert.Contains("CREATE TABLE \"AppAdmissionAssessmentSlotTemplates\"", upgrade);
		Assert.Contains("ALTER TABLE \"AppAdmissionAssessmentSessions\" ADD \"SlotTemplateId\" uuid", upgrade);
		Assert.Contains("ALTER TABLE \"AppAdmissionAssessmentSessions\" ADD CONSTRAINT \"FK_AssessmentSessions_SlotTemplates_SlotTemplateId\" FOREIGN KEY (\"SlotTemplateId\") REFERENCES \"AppAdmissionAssessmentSlotTemplates\" (\"Id\")", upgrade);
		Assert.DoesNotContain("UPDATE \"AppAdmissionAssessmentSessions\"", upgrade);
		Assert.Contains("DROP TABLE \"AppAdmissionAssessmentSlotTemplates\"", downgrade);
		Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
	}

	[Fact]
	public void Certificate_design_migration_generates_additive_scripts_and_matches_current_model()
	{
		using var db = CreateContext();
		const string current = "20261204100000_AddStudentCertificateDesignTemplates";
		var migrations = db.GetService<IMigrationsAssembly>().Migrations;
		Assert.Contains(current, migrations.Keys);
		var previous = migrations.Keys.Where(id => string.CompareOrdinal(id, current) < 0).Max();
		var migrator = db.GetService<IMigrator>();
		var upgrade = migrator.GenerateScript(previous, current);
		var downgrade = migrator.GenerateScript(current, previous);
		Assert.Contains("CREATE TABLE \"AppStudentCertificateDesignTemplates\"", upgrade);
		Assert.Contains("CREATE TABLE \"AppStudentCertificateDesignRevisions\"", upgrade);
		Assert.Contains("REFERENCES \"AppStudentCertificateDesignTemplates\" (\"Id\") ON DELETE RESTRICT", upgrade);
		Assert.Contains("CREATE UNIQUE INDEX \"UX_CertificateDesignTemplate_Tenant_Type_Default\" ON \"AppStudentCertificateDesignTemplates\" (\"TenantId\", \"CertificateType\") WHERE \"IsDefault\" = true", upgrade);
		Assert.DoesNotContain("ALTER TABLE \"AppStudentCertificateTemplates\"", upgrade);
		Assert.DoesNotContain("ALTER TABLE \"AppStudentCertificates\"", upgrade);
		Assert.Contains("DROP TABLE \"AppStudentCertificateDesignRevisions\"", downgrade);
		Assert.Contains("DROP TABLE \"AppStudentCertificateDesignTemplates\"", downgrade);
		Assert.False(db.Database.HasPendingModelChanges());
		Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
	}

	[Theory]
	[InlineData("20260818113000_ProductionizeAdmissionWorkflowEngine", 2)]
	[InlineData("20260903083026_HardenConcessionPolicyLifecycle", 3)]
	[InlineData("20261021110849_MobileHomeworkSubmissionReliability", 1)]
	public void Idempotent_upgrade_terminates_each_guarded_backfill(string migration, int expectedBackfills)
	{
		using var db = CreateContext();
		var migrations = db.GetService<IMigrationsAssembly>().Migrations;
		var previous = migrations.Keys.Where(id => string.CompareOrdinal(id, migration) < 0).Max();
		var script = db.GetService<IMigrator>().GenerateScript(previous, migration, MigrationsSqlGenerationOptions.Idempotent);
		var backfills = Regex.Matches(script, @"\bTHEN\s+(?<update>UPDATE\b.*?)\s+END\s+IF\s*;", RegexOptions.Singleline);

		Assert.Equal(expectedBackfills, backfills.Count);
		foreach (Match backfill in backfills)
			Assert.EndsWith(";", backfill.Groups["update"].Value.TrimEnd());
	}

	private static ShikshaMitraDbContext CreateContext()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		return new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql("Host=127.0.0.1;Port=1;Database=migration_history_offline;Username=unused;Password=unused;Timeout=1")
			.Options);
	}

	private static string FindRepositoryRoot()
	{
		for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
			if (File.Exists(Path.Combine(directory.FullName, "ShikshaMitra.sln"))) return directory.FullName;
		throw new DirectoryNotFoundException("Could not find the backend repository root.");
	}
}
