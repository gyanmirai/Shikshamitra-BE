using System;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LeaveMigrationCollection
{
	public const string Name = "HR leave migration model";
}

[Collection(LeaveMigrationCollection.Name)]
public class EmployeeLeaveHalfDaySessionMigration_Tests
{
	[Fact]
	[Trait("Category", "OfflineMigrationModel")]
	public void Migration_adds_a_nullable_session_and_preserves_existing_leave_requests()
	{
		// Npgsql caches the process switch on first use, including in unrelated translation tests.
		const string setting = "Npgsql.EnableLegacyTimestampBehavior";
		AppContext.TryGetSwitch(setting, out var previous);
		var type = typeof(EmployeeLeaveHalfDaySessionMigration_Tests);
		var assemblyPath = type.Assembly.Location;
		var context = new MigrationLoadContext(assemblyPath);
		try
		{
			AppContext.SetSwitch(setting, false);
			var isolated = context.LoadFromAssemblyPath(assemblyPath).GetType(type.FullName!, throwOnError: true)!;
			var verify = isolated.GetMethod(nameof(VerifyMigration), BindingFlags.NonPublic | BindingFlags.Static)!;
			verify.CreateDelegate<Action>()();
		}
		finally
		{
			AppContext.SetSwitch(setting, previous);
			context.Unload();
		}
	}

	private sealed class MigrationLoadContext(string path) : AssemblyLoadContext(isCollectible: true)
	{
		private readonly AssemblyDependencyResolver _resolver = new(path);

		protected override Assembly? Load(AssemblyName name) =>
			_resolver.ResolveAssemblyToPath(name) is { } file ? LoadFromAssemblyPath(file) : null;
	}

	private static void VerifyMigration()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql("Host=127.0.0.1;Port=1;Database=leave_session_model_offline;Username=validation;Password=unused")
			.Options);
		db.Database.HasPendingModelChanges().ShouldBeFalse();

		var migrator = db.GetService<IMigrator>();
		const string prior = "20261211170000_AddReportCardTemplates";
		const string next = "20261211180000_AddEmployeeLeaveHalfDaySession";
		var upgrade = migrator.GenerateScript(prior, next, MigrationsSqlGenerationOptions.Idempotent);
		upgrade.ShouldContain("ALTER TABLE \"AppEmployeeLeaves\" ADD \"HalfDaySession\" integer;");
		upgrade.ShouldNotContain("UPDATE \"AppEmployeeLeaves\"");
		migrator.GenerateScript(next, prior)
			.ShouldContain("ALTER TABLE \"AppEmployeeLeaves\" DROP COLUMN \"HalfDaySession\";");
	}
}
