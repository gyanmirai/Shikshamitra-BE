using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NSubstitute;
using ShikshaMitra.Employees;
using ShikshaMitra.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.Security.Encryption;
using Xunit;

namespace ShikshaMitra.HR.Payroll.Statutory;

public sealed class HrStatutoryProtectionMigrationPostgresFactAttribute : FactAttribute
{
	public HrStatutoryProtectionMigrationPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HR_STATUTORY_MIGRATION_TEST_POSTGRES")))
			Skip = "Set HR_STATUTORY_MIGRATION_TEST_POSTGRES to a fresh disposable loopback payroll_tests_* database.";
	}
}

public class HrStatutoryProtectionMigration_Tests
{
	private const string Migration = "20261228231328_ProtectHrStatutoryIdentifiers";
	private const string MaintenanceSetting = "ShikshaMitra:Deployment:HrStatutoryProtectionMaintenanceConfirmed";
	private const string Epf = "GJ/AHD/0012345/000/0000001";
	private const string Uan = "101234567890";
	private const string Esic = "37000123450000001";

	[HrStatutoryProtectionMigrationPostgresFact]
	public async Task Populated_upgrade_requires_confirmation_and_encrypts_all_statutory_identifiers()
	{
		HrTestKeys.Initialize();
		var connectionString = Environment.GetEnvironmentVariable("HR_STATUTORY_MIGRATION_TEST_POSTGRES")!;
		var connection = new NpgsqlConnectionStringBuilder(connectionString);
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("payroll_tests_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Migration tests require a disposable loopback payroll_tests_* database.");

		var tenantId = Guid.NewGuid();
		var employeeId = Guid.NewGuid();
		var payrollId = Guid.NewGuid();
		var partialPayrollId = Guid.NewGuid();
		var statutoryId = Guid.NewGuid();
		var nullStatutoryId = Guid.NewGuid();
		var otherEmployeeId = Guid.NewGuid();

		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql(connection.ConnectionString).Options);
		db.GetService<IRelationalDatabaseCreator>().HasTables().ShouldBeFalse();
		await db.Database.ExecuteSqlRawAsync(OldSchema);
		var history = db.GetService<IHistoryRepository>();
		await db.Database.ExecuteSqlRawAsync(history.GetCreateScript());
		foreach (var id in db.Database.GetMigrations().Where(id => id != Migration &&
			id != HrStatutoryProtectionStorageMigration.EvidenceMigrationId))
			await db.Database.ExecuteSqlRawAsync(history.GetInsertScript(new HistoryRow(id, "10.0.16")));

		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "HR_PayrollRunItems" VALUES ({Guid.NewGuid()}, {tenantId}, {Uan}, {Uan});
			INSERT INTO "HR_SalarySlips" VALUES ({Guid.NewGuid()}, {tenantId}, {Uan}, {Uan});
			INSERT INTO "HR_PayslipCorrections" VALUES ({Guid.NewGuid()}, {tenantId}, {Uan}::jsonb, {Uan}::jsonb);
			INSERT INTO "HR_PayrollPreviewEmployees" VALUES ({Guid.NewGuid()}, {tenantId}, {Uan});
			INSERT INTO "AppEmployeeStatutoryEnrollments" VALUES ({Guid.NewGuid()}, {tenantId}, {Uan});
			INSERT INTO "HR_ReportRuns" VALUES ({Guid.NewGuid()}, {tenantId}, {Uan}::jsonb);
			INSERT INTO "HR_ReportRunPages" VALUES ({Guid.NewGuid()}, {tenantId}, {Uan}::jsonb);
			INSERT INTO "AppEmployees" ("Id", "TenantId") VALUES ({employeeId}, {tenantId});
			INSERT INTO "AppEmployees" ("Id", "TenantId") VALUES ({otherEmployeeId}, {tenantId});
			INSERT INTO "AppEmployeePayrollDetails" ("Id", "EmployeeId", "EpfNumber", "UanNumber")
			VALUES ({payrollId}, {employeeId}, {Epf}, {Uan});
			INSERT INTO "AppEmployeePayrollDetails" ("Id", "EmployeeId", "EpfNumber", "UanNumber")
			VALUES ({partialPayrollId}, {otherEmployeeId}, {Epf}, NULL);
			INSERT INTO "HR_EmployeeStatutoryProfileVersions" ("Id", "TenantId", "EmployeeId", "PfNumber", "UanNumber", "EsicInsuranceNumber")
			VALUES ({statutoryId}, {tenantId}, {employeeId}, {Epf}, {Uan}, {Esic});
			INSERT INTO "HR_EmployeeStatutoryProfileVersions" ("Id", "TenantId", "EmployeeId", "PfNumber", "UanNumber", "EsicInsuranceNumber")
			VALUES ({nullStatutoryId}, NULL, {employeeId}, NULL, NULL, NULL);
			""");

		var settings = new Dictionary<string, string?> { [MaintenanceSetting] = "false" };
		var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
		await using var provider = new ServiceCollection().AddSingleton(db).AddSingleton<IConfiguration>(configuration)
			.AddSingleton(Substitute.For<IStringEncryptionService>()).AddLogging().BuildServiceProvider();
		var migrator = new EntityFrameworkCoreShikshaMitraDbSchemaMigrator(provider);

		(await Should.ThrowAsync<InvalidOperationException>(migrator.MigrateAsync)).Message.ShouldContain("coordinated maintenance");
		(await db.Database.GetAppliedMigrationsAsync()).ShouldNotContain(Migration);

		configuration[MaintenanceSetting] = "true";
		await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "HR_ReportRunPages" ADD CONSTRAINT "SimulatedFailure" CHECK (length("RowsJson"::text) < 20)""");
		await Should.ThrowAsync<PostgresException>(migrator.MigrateAsync);
		(await ProtectionRecovery.ScalarAsync<string>(connectionString, () => new("""SELECT "InsuranceNumber" FROM "AppEmployeeStatutoryEnrollments" """))).ShouldBe(Uan);
		await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "HR_ReportRunPages" DROP CONSTRAINT "SimulatedFailure" """);
		await migrator.MigrateAsync();
		await ProtectionRecovery.RestoreIfRequestedAsync(connection);
		connectionString = connection.ConnectionString;
		db.Database.SetConnectionString(connectionString);
		(await db.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();

		var protection = new EmployeeFieldProtection(
			Environment.GetEnvironmentVariable("SHIKSHAMITRA_HR_ACTIVE_KEY"),
			Environment.GetEnvironmentVariable("SHIKSHAMITRA_HR_LOOKUP_KEY"),
			id => Environment.GetEnvironmentVariable($"SHIKSHAMITRA_HR_KEY_{id}"));

		await VerifyEvidenceAsync(() => new("SELECT \"EmployeeStateInsuranceNumber\" FROM \"HR_PayrollRunItems\""), "EmployeeStateInsuranceNumber", "Run");
		await VerifyEvidenceAsync(() => new("SELECT \"StatutoryApplicationJson\" FROM \"HR_PayrollRunItems\""), "StatutoryApplicationJson", "Run");
		await VerifyEvidenceAsync(() => new("SELECT \"EmployeeStateInsuranceNumber\" FROM \"HR_SalarySlips\""), "EmployeeStateInsuranceNumber", "Slip");
		await VerifyEvidenceAsync(() => new("SELECT \"StatutoryApplicationJson\" FROM \"HR_SalarySlips\""), "StatutoryApplicationJson", "Slip");
		await VerifyEvidenceAsync(() => new("SELECT \"OriginalSnapshotJson\" FROM \"HR_PayslipCorrections\""), "OriginalSnapshotJson", "Correction");
		await VerifyEvidenceAsync(() => new("SELECT \"CandidateJson\" FROM \"HR_PayslipCorrections\""), "CandidateJson", "Correction");
		await VerifyEvidenceAsync(() => new("SELECT \"ItemJson\" FROM \"HR_PayrollPreviewEmployees\""), "ItemJson", "Preview");
		await VerifyEvidenceAsync(() => new("SELECT \"InsuranceNumber\" FROM \"AppEmployeeStatutoryEnrollments\""), "InsuranceNumber", "Enrollment");
		await VerifyEvidenceAsync(() => new("SELECT \"ResultJson\" FROM \"HR_ReportRuns\""), "ResultJson", "Report");
		await VerifyEvidenceAsync(() => new("SELECT \"RowsJson\" FROM \"HR_ReportRunPages\""), "RowsJson", "Report");

		async Task VerifyEvidenceAsync(Func<NpgsqlCommand> query, string field, string purpose)
		{
			var cipher = await ProtectionRecovery.ScalarAsync<string>(connectionString, query);
			cipher.ShouldNotContain(Uan);
			Encoding.UTF8.GetString(protection.Decrypt(tenantId, $"{purpose}.{field}", Convert.FromBase64String(cipher))).ShouldBe(Uan);
			Should.Throw<System.Security.Cryptography.CryptographicException>(() =>
				protection.Decrypt(Guid.NewGuid(), $"{purpose}.{field}", Convert.FromBase64String(cipher)));
		}

		var payrollEpf = await ProtectionRecovery.ScalarAsync<string>(connectionString, () => new("SELECT \"EpfNumber\" FROM \"AppEmployeePayrollDetails\" WHERE \"Id\" = @value"), payrollId);
		var payrollUan = await ProtectionRecovery.ScalarAsync<string>(connectionString, () => new("SELECT \"UanNumber\" FROM \"AppEmployeePayrollDetails\" WHERE \"Id\" = @value"), payrollId);
		var statPf = await ProtectionRecovery.ScalarAsync<string>(connectionString, () => new("SELECT \"PfNumber\" FROM \"HR_EmployeeStatutoryProfileVersions\" WHERE \"Id\" = @value"), statutoryId);
		var statUan = await ProtectionRecovery.ScalarAsync<string>(connectionString, () => new("SELECT \"UanNumber\" FROM \"HR_EmployeeStatutoryProfileVersions\" WHERE \"Id\" = @value"), statutoryId);
		var statEsic = await ProtectionRecovery.ScalarAsync<string>(connectionString, () => new("SELECT \"EsicInsuranceNumber\" FROM \"HR_EmployeeStatutoryProfileVersions\" WHERE \"Id\" = @value"), statutoryId);

		payrollEpf.ShouldNotBe(Epf);
		payrollUan.ShouldNotBe(Uan);
		statPf.ShouldNotBe(Epf);
		statUan.ShouldNotBe(Uan);
		statEsic.ShouldNotBe(Esic);

		Encoding.UTF8.GetString(protection.Decrypt(tenantId, "Payroll.EpfNumber", Convert.FromBase64String(payrollEpf))).ShouldBe(Epf);
		Encoding.UTF8.GetString(protection.Decrypt(tenantId, "Payroll.UanNumber", Convert.FromBase64String(payrollUan))).ShouldBe(Uan);
		Encoding.UTF8.GetString(protection.Decrypt(tenantId, "Statutory.PfNumber", Convert.FromBase64String(statPf))).ShouldBe(Epf);
		Encoding.UTF8.GetString(protection.Decrypt(tenantId, "Statutory.UanNumber", Convert.FromBase64String(statUan))).ShouldBe(Uan);
		Encoding.UTF8.GetString(protection.Decrypt(tenantId, "Statutory.EsicInsuranceNumber", Convert.FromBase64String(statEsic))).ShouldBe(Esic);

		var partialEpf = await ProtectionRecovery.ScalarAsync<string>(connectionString, () => new("SELECT \"EpfNumber\" FROM \"AppEmployeePayrollDetails\" WHERE \"Id\" = @value"), partialPayrollId);
		Encoding.UTF8.GetString(protection.Decrypt(tenantId, "Payroll.EpfNumber", Convert.FromBase64String(partialEpf))).ShouldBe(Epf);
		(await ProtectionRecovery.ScalarAsync<object>(connectionString, () => new("SELECT \"UanNumber\" FROM \"AppEmployeePayrollDetails\" WHERE \"Id\" = @value"), partialPayrollId))
			.ShouldBe(DBNull.Value);
		(await ProtectionRecovery.ScalarAsync<object>(connectionString, () => new("SELECT \"PfNumber\" FROM \"HR_EmployeeStatutoryProfileVersions\" WHERE \"Id\" = @value"), nullStatutoryId))
			.ShouldBe(DBNull.Value);
	}

	private const string OldSchema = """
		CREATE TABLE "HR_PayrollRunItems" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "EmployeeStateInsuranceNumber" varchar(100), "StatutoryApplicationJson" text);
		CREATE TABLE "HR_SalarySlips" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "EmployeeStateInsuranceNumber" varchar(100), "StatutoryApplicationJson" text);
		CREATE TABLE "HR_PayslipCorrections" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "OriginalSnapshotJson" jsonb, "CandidateJson" jsonb);
		CREATE TABLE "HR_PayrollPreviewEmployees" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "ItemJson" text);
		CREATE TABLE "AppEmployeeStatutoryEnrollments" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "InsuranceNumber" varchar(100));
		CREATE TABLE "HR_ReportRuns" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "ResultJson" jsonb);
		CREATE TABLE "HR_ReportRunPages" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "RowsJson" jsonb);
		CREATE TABLE "AppEmployees" ("Id" uuid PRIMARY KEY, "TenantId" uuid);
		CREATE TABLE "AppEmployeePayrollDetails" (
			"Id" uuid PRIMARY KEY, "EmployeeId" uuid NOT NULL REFERENCES "AppEmployees"("Id"),
			"EpfNumber" varchar(50), "UanNumber" varchar(50));
		CREATE TABLE "HR_EmployeeStatutoryProfileVersions" (
			"Id" uuid PRIMARY KEY, "TenantId" uuid, "EmployeeId" uuid NOT NULL,
			"PfNumber" varchar(50), "UanNumber" varchar(50), "EsicInsuranceNumber" varchar(100));
		""";
}
