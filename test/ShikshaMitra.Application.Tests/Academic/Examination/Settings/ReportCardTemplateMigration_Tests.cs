using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using NSubstitute;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Migrations;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Academic.Examination.Settings;

[Collection(OfflineMigrationCollection.Name)]
public class ReportCardTemplateMigration_Tests
{
	private const string Prior = "20261211160000_AddPublishedReportCardSnapshots";
	private const string BeforeTemplates = "20261211160000_RemoveCommunicationPriorityRank";
	private const string Next = "20261211170000_AddReportCardTemplates";

	[Fact]
	[Trait("Category", "OfflineMigrationModel")]
	public void Template_migration_adds_two_tables_and_preserves_pilot_snapshots() =>
		OfflineMigrationModel.Verify(typeof(ReportCardTemplateMigration_Tests), nameof(VerifyMigration));

	private static void VerifyMigration()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql("Host=127.0.0.1;Port=1;Database=report_card_templates_offline;Username=validation;Password=unused").Options);
		var migrations = db.GetService<IMigrationsAssembly>();
		var current = db.GetService<IDesignTimeModel>().Model;
		var snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(migrations.ModelSnapshot!.Model, designTime: true);
		var changes = db.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), current.GetRelationalModel());
		changes.ShouldBeEmpty(string.Join(Environment.NewLine, db.GetService<IMigrationsSqlGenerator>().Generate(changes, current)
			.Select(command => command.CommandText)));
		current.FindEntityType(typeof(ReportCardTemplate))!.FindProperty(nameof(ReportCardTemplate.ConcurrencyStamp))!
			.IsConcurrencyToken.ShouldBeTrue();
		var migrator = db.GetService<IMigrator>();
		var upgrade = migrator.GenerateScript(BeforeTemplates, Next, MigrationsSqlGenerationOptions.Idempotent);
		upgrade.ShouldContain("CREATE TABLE \"academic_ReportCardTemplates\"");
		upgrade.ShouldContain("CREATE TABLE \"academic_ReportCardTemplateRevisions\"");
		upgrade.ShouldContain("CREATE UNIQUE INDEX \"IX_ReportCardTemplates_TenantId_StandardId\"");
		upgrade.ShouldContain("CREATE UNIQUE INDEX \"IX_ReportCardTemplateRevisions_TemplateId_Number\"");
		upgrade.ShouldNotContain("academic_ExamResultDetails");
		var downgrade = migrator.GenerateScript(Next, BeforeTemplates);
		downgrade.ShouldContain("DROP TABLE \"academic_ReportCardTemplates\"");
		downgrade.ShouldContain("DROP TABLE \"academic_ReportCardTemplateRevisions\"");
		downgrade.ShouldNotContain("academic_ExamResultDetails");
	}

	[ReportCardTemplatePostgresFact]
	[Trait("Category", "OfflineMigrationModel")]
	public async Task PostgreSQL_preserves_a_published_card_and_serializes_template_writes()
	{
		var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ReportCardTemplatePostgresFactAttribute.Variable));
		settings.Host.ShouldBe("127.0.0.1");
		settings.Database!.ShouldStartWith("report_card_template_tests_");
		settings.SearchPath = $"template_test_{Guid.NewGuid():N}";
		await using var connection = new NpgsqlConnection(settings.ConnectionString);
		await connection.OpenAsync();
		await ExecuteAsync(connection, $"CREATE SCHEMA {settings.SearchPath}");
		try
		{
			AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", false);
			ShikshaMitraEfCoreEntityExtensionMappings.Configure();
			await using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(connection).Options);
			var migrator = db.GetService<IMigrator>();
			await ExecuteAsync(connection, """
				CREATE TABLE "academic_ExamResultDetails" ("Id" uuid PRIMARY KEY);
				CREATE TABLE "__EFMigrationsHistory" ("MigrationId" varchar(150) PRIMARY KEY, "ProductVersion" varchar(32) NOT NULL);
				""");
			await ExecuteAsync(connection, migrator.GenerateScript("20261211123000_AddPeriodLessonLogs", Prior));
			await ExecuteAsync(connection, """
				INSERT INTO "academic_ExamResultDetails" ("Id", "ReportCardJson", "ReportCardPublishedAt", "ReportCardPublishedById")
				VALUES ('10000000-0000-0000-0000-000000000001', '{"grade":"A"}', '2026-12-11 10:00:00+00', '20000000-0000-0000-0000-000000000001');
				""");
			var upgrade = migrator.GenerateScript(BeforeTemplates, Next, MigrationsSqlGenerationOptions.Idempotent);
			await ExecuteAsync(connection, upgrade);
			await ExecuteAsync(connection, upgrade);

			await using var otherConnection = new NpgsqlConnection(settings.ConnectionString);
			await otherConnection.OpenAsync();
			await using (var firstWrite = await connection.BeginTransactionAsync())
			{
				await ExecuteAsync(connection, InsertDraft("30000000-0000-0000-0000-000000000001"), firstWrite);
				var secondWrite = ExecuteAsync(otherConnection, InsertDraft("30000000-0000-0000-0000-000000000002"));
				await firstWrite.CommitAsync();
				var collision = await Should.ThrowAsync<PostgresException>(() => secondWrite);
				collision.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
				collision.ConstraintName.ShouldBe("IX_ReportCardTemplates_TenantId_StandardId");
			}
			await VerifyOverlappingEditsAsync(connection, otherConnection);
			await VerifyActivationReadersSerializeAsync(settings.ConnectionString, otherConnection, db);

			await ExecuteAsync(connection, migrator.GenerateScript(Next, BeforeTemplates));
			await using var snapshot = new NpgsqlCommand("""
				SELECT "ReportCardJson" FROM "academic_ExamResultDetails"
				WHERE "ReportCardPublishedAt" = '2026-12-11 10:00:00+00' AND "ReportCardPublishedById" = '20000000-0000-0000-0000-000000000001'
				""", connection);
			(await snapshot.ExecuteScalarAsync()).ShouldBe("{\"grade\":\"A\"}");
		}
		finally
		{
			await ExecuteAsync(connection, $"DROP SCHEMA {settings.SearchPath} CASCADE");
		}
	}

	private static async Task VerifyOverlappingEditsAsync(NpgsqlConnection firstConnection, NpgsqlConnection secondConnection)
	{
		await using var first = new TemplateEditContext(new DbContextOptionsBuilder<TemplateEditContext>().UseNpgsql(firstConnection).Options);
		await using var second = new TemplateEditContext(new DbContextOptionsBuilder<TemplateEditContext>().UseNpgsql(secondConnection).Options);
		var firstDraft = await first.Set<ReportCardTemplate>().SingleAsync();
		var secondDraft = await second.Set<ReportCardTemplate>().SingleAsync();
		firstDraft.ConcurrencyStamp.ShouldBe(secondDraft.ConcurrencyStamp);
		firstDraft.ConcurrencyStamp = "winner-stamp";
		secondDraft.ConcurrencyStamp = "loser-stamp";

		await using (var transaction = await first.Database.BeginTransactionAsync())
		{
			await first.SaveChangesAsync();
			var competing = second.SaveChangesAsync();
			await transaction.CommitAsync();
			await Should.ThrowAsync<DbUpdateConcurrencyException>(() => competing);
		}

		(await second.Set<ReportCardTemplate>().AsNoTracking().SingleAsync()).ConcurrencyStamp.ShouldBe("winner-stamp");
	}

	private static async Task VerifyActivationReadersSerializeAsync(string connectionString, NpgsqlConnection otherConnection,
		ShikshaMitraDbContext db)
	{
		var tenant = Guid.Parse("40000000-0000-0000-0000-000000000001");
		var standard = Guid.Parse("50000000-0000-0000-0000-000000000001");
		await using var otherDb = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql(otherConnection).Options);
		var firstProvider = Substitute.For<IDbContextProvider<ShikshaMitraDbContext>>();
		firstProvider.GetDbContextAsync().Returns(db);
		var secondProvider = Substitute.For<IDbContextProvider<ShikshaMitraDbContext>>();
		secondProvider.GetDbContextAsync().Returns(otherDb);
		var first = new EfCoreReportCardTemplateRepository(firstProvider);
		var second = new EfCoreReportCardTemplateRepository(secondProvider);

		await using var winner = await db.Database.BeginTransactionAsync();
		await using var follower = await otherDb.Database.BeginTransactionAsync();
		await first.LockForActivationAsync(tenant, standard);
		var pending = second.LockForActivationAsync(tenant, standard);
		await using var observer = new NpgsqlConnection(connectionString);
		await observer.OpenAsync();
		await using var waitState = new NpgsqlCommand("SELECT wait_event_type FROM pg_stat_activity WHERE pid = @pid",
			observer);
		waitState.Parameters.AddWithValue("pid", otherConnection.ProcessID);
		var deadline = DateTime.UtcNow.AddSeconds(5);
		var isWaiting = false;
		while (!pending.IsCompleted && DateTime.UtcNow < deadline)
		{
			if ((await waitState.ExecuteScalarAsync()) as string == "Lock")
			{
				isWaiting = true;
				break;
			}
			await Task.Delay(20);
		}
		await db.Database.ExecuteSqlRawAsync("""
			UPDATE "academic_ReportCardTemplates" SET "ConcurrencyStamp" = 'activated-stamp', "HasUnactivatedChanges" = false
			""");
		await winner.CommitAsync();
		await pending.WaitAsync(TimeSpan.FromSeconds(10));
		isWaiting.ShouldBeTrue();
		await using var refreshed = new NpgsqlCommand("""
			SELECT "ConcurrencyStamp" FROM "academic_ReportCardTemplates" WHERE NOT "HasUnactivatedChanges"
			""", otherConnection, (NpgsqlTransaction)follower.GetDbTransaction());
		(await refreshed.ExecuteScalarAsync()).ShouldBe("activated-stamp");
		await follower.CommitAsync();
	}

	private static string InsertDraft(string id) => $$"""
		INSERT INTO "academic_ReportCardTemplates" ("Id", "TenantId", "StandardId", "DraftJson", "HasUnactivatedChanges", "ConcurrencyStamp", "ExtraProperties", "CreationTime")
		VALUES ('{{id}}', '40000000-0000-0000-0000-000000000001', '50000000-0000-0000-0000-000000000001', '[]', true, 'test-stamp', '{}', now());
		""";

	private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, NpgsqlTransaction? transaction = null)
	{
		await using var command = new NpgsqlCommand(sql, connection, transaction);
		await command.ExecuteNonQueryAsync();
	}

	private sealed class TemplateEditContext(DbContextOptions<TemplateEditContext> options) : DbContext(options)
	{
		protected override void OnModelCreating(ModelBuilder modelBuilder) =>
			new ReportCardTemplateConfiguration().Configure(modelBuilder.Entity<ReportCardTemplate>());
	}
}

public class ReportCardTemplatePostgresFactAttribute : FactAttribute
{
	public const string Variable = "REPORT_CARD_TEMPLATE_TEST_POSTGRES";

	public ReportCardTemplatePostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
			Skip = $"Set {Variable} to a disposable loopback report_card_template_tests_* database.";
	}
}
