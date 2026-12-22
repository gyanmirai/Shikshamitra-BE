using System.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Migrations;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Employees;

public class EmployeeFamilyMemberMigration_Tests
{
	private const string IndexName = "IX_EmployeeFamilyMembers_EmployeeId_RelationType_Unique";
	private const string Filter = "\"IsDeleted\" = false";

	[Fact]
	[Trait("Category", "OfflineMigrationModel")]
	public void Current_model_snapshot_and_migration_preserve_one_active_relationship()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var db = CreateOfflineContext();
		var migrations = db.GetService<IMigrationsAssembly>();
		var current = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(EmployeeFamilyMember))!;
		var snapshot = migrations.ModelSnapshot!.Model.FindEntityType(typeof(EmployeeFamilyMember).FullName!)!;
		var currentIndex = current.GetIndexes().Single(index => index.GetDatabaseName() == IndexName);
		var snapshotIndex = snapshot.GetIndexes().Single(index => index.GetDatabaseName() == IndexName);
		currentIndex.IsUnique.ShouldBeTrue();
		snapshotIndex.IsUnique.ShouldBeTrue();
		currentIndex.GetFilter().ShouldBe(Filter);
		snapshotIndex.GetFilter().ShouldBe(Filter);

		var migration = new AllowReaddingEmployeeFamilyContacts();
		migration.UpOperations.Count.ShouldBe(2);
		migration.UpOperations.OfType<DropIndexOperation>().Single().Name.ShouldBe(IndexName);
		var replacement = migration.UpOperations.OfType<CreateIndexOperation>().Single();
		replacement.IsUnique.ShouldBeTrue();
		replacement.Columns.ShouldBe(new[] { "EmployeeId", "RelationType" });
		replacement.Filter.ShouldBe(Filter);
		migration.DownOperations.OfType<CreateIndexOperation>().Single().Filter.ShouldBeNull();

		var upgrade = db.GetService<IMigrator>().GenerateScript(
			"20261221181825_AddTenantHrAvailabilityHistory",
			"20261222110119_AllowReaddingEmployeeFamilyContacts", MigrationsSqlGenerationOptions.Idempotent);
		upgrade.ShouldContain($"DROP INDEX \"{IndexName}\";");
		upgrade.ShouldContain($"CREATE UNIQUE INDEX \"{IndexName}\"");
		upgrade.ShouldContain($"WHERE {Filter}");
		upgrade.ShouldNotContain("DELETE FROM \"AppEmployeeFamilyMembers\"");
	}

	[Fact]
	public void Upgrading_an_existing_removed_contact_preserves_it_and_allows_only_one_active_contact()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var db = CreateOfflineContext();
		using var connection = new SqliteConnection("Data Source=:memory:");
		connection.Open();
		Execute(connection, "CREATE TABLE \"AppEmployeeFamilyMembers\" (\"Id\" TEXT PRIMARY KEY, \"EmployeeId\" TEXT NOT NULL, \"RelationType\" INTEGER NOT NULL, \"IsDeleted\" BOOLEAN NOT NULL);");
		Execute(connection, $"CREATE UNIQUE INDEX \"{IndexName}\" ON \"AppEmployeeFamilyMembers\" (\"EmployeeId\", \"RelationType\");");
		Execute(connection, "INSERT INTO \"AppEmployeeFamilyMembers\" VALUES ('removed', 'synthetic-staff', 1, true);");

		var commands = db.GetService<IMigrationsSqlGenerator>().Generate(
			new AllowReaddingEmployeeFamilyContacts().UpOperations, db.GetService<IDesignTimeModel>().Model);
		using (var transaction = connection.BeginTransaction())
		{
			foreach (var command in commands)
			{
				using var sql = connection.CreateCommand();
				sql.Transaction = transaction;
				sql.CommandText = command.CommandText;
				sql.ExecuteNonQuery();
			}
			transaction.Commit();
		}

		Execute(connection, "INSERT INTO \"AppEmployeeFamilyMembers\" VALUES ('current', 'synthetic-staff', 1, false);");
		var error = Should.Throw<SqliteException>(() => Execute(connection,
			"INSERT INTO \"AppEmployeeFamilyMembers\" VALUES ('duplicate', 'synthetic-staff', 1, false);"));
		error.SqliteErrorCode.ShouldBe(19);
		using var count = connection.CreateCommand();
		count.CommandText = "SELECT COUNT(*) FROM \"AppEmployeeFamilyMembers\"";
		count.ExecuteScalar().ShouldBe(2L);
	}

	private static ShikshaMitraDbContext CreateOfflineContext() => new(
		new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql("Host=127.0.0.1;Port=1;Database=family_contact_model_offline;Username=validation;Password=unused")
			.Options);

	private static void Execute(SqliteConnection connection, string commandText)
	{
		using var command = connection.CreateCommand();
		command.CommandText = commandText;
		command.ExecuteNonQuery();
	}
}
