using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using ShikshaMitra.Employees;
using ShikshaMitra.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.Security.Encryption;
using Xunit;

namespace ShikshaMitra.HR.Employees;

public sealed class EmployeeProtectionMigrationPostgresFactAttribute : FactAttribute
{
	public EmployeeProtectionMigrationPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HR_PROTECTION_MIGRATION_TEST_POSTGRES")))
			Skip = "Set HR_PROTECTION_MIGRATION_TEST_POSTGRES to a fresh disposable loopback payroll_tests_* database.";
	}
}

public class EmployeeProtectionMigration_Tests : ShikshaMitraEntityFrameworkCoreTestBase
{
	private const string Migration = "20261223080725_ProtectEmployeeDataAndScopePayrollMonths";
	private const string MaintenanceSetting = "ShikshaMitra:Deployment:HrProtectionMaintenanceConfirmed";
	private const string Pan = "SYNTH1234A";
	private const string Aadhaar = "123456789012";
	private const string Facts = "{\"NetPay\":877.55,\"EmployeeName\":\"Synthetic Staff\"}";
	private static readonly byte[] Pdf = Encoding.UTF8.GetBytes("%PDF-1.7\nSynthetic fixture\n%%EOF");
	private static readonly Guid Tenant = Guid.NewGuid();
	private static readonly Guid OtherTenant = Guid.NewGuid();
	private static readonly Guid Employee = Guid.NewGuid();
	private static readonly Guid OtherEmployee = Guid.NewGuid();
	private static readonly Guid Document = Guid.NewGuid();

	[EmployeeProtectionMigrationPostgresFact]
	public async Task Populated_upgrade_is_coordinated_transactional_and_preserves_protected_values()
	{
		HrTestKeys.Initialize();
		var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HR_PROTECTION_MIGRATION_TEST_POSTGRES"));
		if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			connection.Database?.StartsWith("payroll_tests_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Migration tests require a disposable loopback payroll_tests_* database.");
		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql(connection.ConnectionString).Options);
		db.GetService<IRelationalDatabaseCreator>().HasTables().ShouldBeFalse();
		await db.Database.ExecuteSqlRawAsync(OldSchema);
		var history = db.GetService<IHistoryRepository>();
		await db.Database.ExecuteSqlRawAsync(history.GetCreateScript());
		foreach (var id in db.Database.GetMigrations().Where(id => id != Migration))
			await db.Database.ExecuteSqlRawAsync(history.GetInsertScript(new HistoryRow(id, "10.0.16")));
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "AppEmployees" ("Id", "TenantId", "PanNo", "AdharNo", "BankDetails_BankName",
				"BankDetails_BranchName", "BankDetails_AccountHolderName", "BankDetails_AccountNumber", "BankDetails_IfscCode", "EmployeeCode")
			VALUES ({Employee}, {Tenant}, {Pan}, {Aadhaar}, {"Synthetic Bank"}, {"Synthetic Branch"}, {"Synthetic Staff"},
				{"0000123456"}, {"QAIF0000001"}, {"QA-LEGACY"});
			INSERT INTO "AppEmployees" ("Id", "TenantId", "PanNo", "AdharNo", "EmployeeCode")
			VALUES ({OtherEmployee}, {OtherTenant}, {Pan}, {Aadhaar}, {"QA-OTHER"});
			INSERT INTO "AppEmployeePayrollDetails" ("Id", "EmployeeId", "BankName", "BranchName", "AccountHolderName", "AccountNumber", "IfscCode")
			VALUES ({Guid.NewGuid()}, {Employee}, {"Synthetic Bank"}, {"Synthetic Branch"}, {"Synthetic Staff"}, {"0000123456"}, {"QAIF0000001"});
			INSERT INTO "HR_PayslipDocuments" ("Id", "TenantId", "EmployeeId", "FactsJson", "Pdf", "Sha256")
			VALUES ({Document}, {Tenant}, {Employee}, CAST({Facts} AS jsonb), {Pdf}, {"invalid-synthetic-checksum"});
			""");
		var approval = new Dictionary<string, string?> { [MaintenanceSetting] = "false" };
		var configuration = new ConfigurationBuilder().AddInMemoryCollection(approval).Build();
		await using var provider = new ServiceCollection().AddSingleton(db).AddSingleton<IConfiguration>(configuration)
			.AddSingleton(GetRequiredService<IStringEncryptionService>())
			.AddLogging().BuildServiceProvider();
		var migrator = new EntityFrameworkCoreShikshaMitraDbSchemaMigrator(provider);
		(await Should.ThrowAsync<InvalidOperationException>(migrator.MigrateAsync)).Message.ShouldContain("coordinated maintenance");
		(await db.Database.GetAppliedMigrationsAsync()).ShouldNotContain(Migration);
		configuration[MaintenanceSetting] = "true";
		(await Should.ThrowAsync<InvalidOperationException>(migrator.MigrateAsync)).Message.ShouldContain("checksum");
		(await db.Database.GetAppliedMigrationsAsync()).ShouldNotContain(Migration);
		(await ProtectionRecovery.ScalarAsync<long>(connection.ConnectionString, () => new("SELECT count(*) FROM information_schema.columns WHERE table_name = 'AppEmployees' AND column_name = 'PanLookup'")))
			.ShouldBe(0);
		(await ProtectionRecovery.ScalarAsync<string>(connection.ConnectionString, () => new("SELECT \"PanNo\" FROM \"AppEmployees\""))).ShouldBe(Pan);
		(await ProtectionRecovery.ScalarAsync<byte[]>(connection.ConnectionString, () => new("SELECT \"Pdf\" FROM \"HR_PayslipDocuments\""))).ShouldBe(Pdf);
		var sha = Convert.ToHexString(SHA256.HashData(Pdf));
		await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"HR_PayslipDocuments\" SET \"Sha256\" = {sha} WHERE \"Id\" = {Document}");
		await migrator.MigrateAsync();
		await ProtectionRecovery.RestoreIfRequestedAsync(connection);
		db.Database.SetConnectionString(connection.ConnectionString);
		(await db.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
		(await ProtectionRecovery.ScalarAsync<long>(connection.ConnectionString, () => new("SELECT count(*) FROM \"AppEmployees\""))).ShouldBe(2);
		(await ProtectionRecovery.ScalarAsync<long>(connection.ConnectionString, () => new("SELECT count(*) FROM \"AppEmployeePayrollDetails\""))).ShouldBe(1);
		(await ProtectionRecovery.ScalarAsync<long>(connection.ConnectionString, () => new("SELECT count(*) FROM \"HR_PayslipDocuments\""))).ShouldBe(1);
		(await ProtectionRecovery.ScalarAsync<long>(connection.ConnectionString, () => new("SELECT count(*) FROM \"AppEmployees\" WHERE \"EmployeeCode\" = 'QA-LEGACY'"))).ShouldBe(1);
		var protection = new EmployeeFieldProtection(Environment.GetEnvironmentVariable("SHIKSHAMITRA_HR_ACTIVE_KEY"),
			Environment.GetEnvironmentVariable("SHIKSHAMITRA_HR_LOOKUP_KEY"),
			id => Environment.GetEnvironmentVariable($"SHIKSHAMITRA_HR_KEY_{id}"));
		var protectedPan = await ProtectionRecovery.ScalarAsync<string>(connection.ConnectionString, () => new("SELECT \"PanNo\" FROM \"AppEmployees\" WHERE \"EmployeeCode\" = 'QA-LEGACY'"));
		protectedPan.ShouldNotBe(Pan);
		Encoding.UTF8.GetString(protection.Decrypt(Tenant, "Employee.PanNo", Convert.FromBase64String(protectedPan))).ShouldBe(Pan);
		(await ProtectionRecovery.ScalarAsync<string>(connection.ConnectionString, () => new("SELECT \"PanLookup\" FROM \"AppEmployees\" WHERE \"EmployeeCode\" = 'QA-LEGACY'")))
			.ShouldBe(EmployeeFieldProtection.PanLookup(Tenant, Pan));
		(await ProtectionRecovery.ScalarAsync<string>(connection.ConnectionString, () => new("SELECT \"AdharLookup\" FROM \"AppEmployees\" WHERE \"EmployeeCode\" = 'QA-LEGACY'")))
			.ShouldBe(EmployeeFieldProtection.AdharLookup(Tenant, Aadhaar));
		(await ProtectionRecovery.ScalarAsync<string>(connection.ConnectionString, () => new("SELECT \"PanLookup\" FROM \"AppEmployees\" WHERE \"EmployeeCode\" = 'QA-OTHER'")))
			.ShouldBe(EmployeeFieldProtection.PanLookup(OtherTenant, Pan));
		(await ProtectionRecovery.ScalarAsync<long>(connection.ConnectionString, () => new("SELECT count(DISTINCT \"PanLookup\") FROM \"AppEmployees\""))).ShouldBe(2);
		(await ProtectionRecovery.ScalarAsync<long>(connection.ConnectionString, () => new("SELECT count(*) FROM \"AppEmployees\" WHERE \"EmployeeCode\" = 'QA-OTHER' AND \"BankDetails_AccountNumber\" IS NULL"))).ShouldBe(1);
		foreach (var (field, expected) in new[] { ("BankName", "Synthetic Bank"), ("BranchName", "Synthetic Branch"),
			("AccountHolderName", "Synthetic Staff"), ("AccountNumber", "0000123456"), ("IfscCode", "QAIF0000001") })
		{
			var employeeValue = await ProtectionRecovery.ScalarAsync<string>(connection.ConnectionString,
				() => new("""SELECT to_jsonb(e) ->> @value FROM "AppEmployees" e WHERE "EmployeeCode" = 'QA-LEGACY'"""), "BankDetails_" + field);
			var payrollValue = await ProtectionRecovery.ScalarAsync<string>(connection.ConnectionString,
				() => new("""SELECT to_jsonb(p) ->> @value FROM "AppEmployeePayrollDetails" p"""), field);
			Encoding.UTF8.GetString(protection.Decrypt(Tenant, "Employee." + field, Convert.FromBase64String(employeeValue))).ShouldBe(expected);
			Encoding.UTF8.GetString(protection.Decrypt(Tenant, "Payroll." + field, Convert.FromBase64String(payrollValue))).ShouldBe(expected);
		}
		var protectedPdf = await ProtectionRecovery.ScalarAsync<byte[]>(connection.ConnectionString, () => new("SELECT \"Pdf\" FROM \"HR_PayslipDocuments\""));
		protectedPdf.ShouldNotBe(Pdf);
		protection.Decrypt(Tenant, "Payslip.Pdf", protectedPdf).ShouldBe(Pdf);
		(await ProtectionRecovery.ScalarAsync<string>(connection.ConnectionString, () => new("SELECT \"Sha256\" FROM \"HR_PayslipDocuments\""))).ShouldBe(sha);
		var protectedFacts = await ProtectionRecovery.ScalarAsync<string>(connection.ConnectionString, () => new("SELECT \"FactsJson\" FROM \"HR_PayslipDocuments\""));
		var recoveredFacts = Encoding.UTF8.GetString(protection.Decrypt(Tenant, "Payslip.Facts", Convert.FromBase64String(protectedFacts)));
		using var originalFacts = System.Text.Json.JsonDocument.Parse(Facts);
		using var migratedFacts = System.Text.Json.JsonDocument.Parse(recoveredFacts);
		System.Text.Json.JsonElement.DeepEquals(originalFacts.RootElement, migratedFacts.RootElement).ShouldBeTrue();
	}

	private const string OldSchema = """
		CREATE TABLE "AppEmployees" (
			"Id" uuid PRIMARY KEY, "TenantId" uuid, "PanNo" varchar(10) NOT NULL, "AdharNo" varchar(12) NOT NULL,
			"BankDetails_AccountHolderName" text, "BankDetails_AccountNumber" text, "BankDetails_BankName" text,
			"BankDetails_BranchName" text, "BankDetails_IfscCode" text, "EmployeeCode" text NOT NULL,
			"IsDeleted" boolean NOT NULL DEFAULT false);
		CREATE UNIQUE INDEX "IX_Employees_TenantId_PanNo_Unique" ON "AppEmployees" ("TenantId", "PanNo") WHERE "IsDeleted" = false;
		CREATE UNIQUE INDEX "IX_Employees_TenantId_AdharNo_Unique" ON "AppEmployees" ("TenantId", "AdharNo") WHERE "IsDeleted" = false;
		CREATE TABLE "AppEmployeePayrollDetails" ("Id" uuid PRIMARY KEY, "EmployeeId" uuid NOT NULL REFERENCES "AppEmployees"("Id"),
			"BankName" varchar(200), "BranchName" varchar(200), "AccountHolderName" varchar(200), "AccountNumber" varchar(50), "IfscCode" varchar(11));
		CREATE TABLE "HR_PayslipDocuments" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "EmployeeId" uuid NOT NULL,
			"FactsJson" jsonb NOT NULL, "Pdf" bytea NOT NULL, "Sha256" varchar(64) NOT NULL);
		CREATE TABLE "AppPayElements" ("Id" uuid PRIMARY KEY, "Dependent_Percentage" real, "Dependent_Amount" real);
		""";
}
