using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Migrations;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(OfflineMigrationCollection.Name)]
public class EmployeeLeaveHalfDaySessionMigration_Tests
{
	[Fact]
	[Trait("Category", "OfflineMigrationModel")]
	public void Migration_adds_a_nullable_session_and_preserves_existing_leave_requests() =>
		OfflineMigrationModel.Verify(typeof(EmployeeLeaveHalfDaySessionMigration_Tests), nameof(VerifyMigration));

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
