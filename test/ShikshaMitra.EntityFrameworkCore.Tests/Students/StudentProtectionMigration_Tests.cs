using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using ShikshaMitra.Students;
using Shouldly;
using Volo.Abp.Security.Encryption;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore.Tests.Students;

public sealed class StudentProtectionPostgresFactAttribute : FactAttribute
{
	public StudentProtectionPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("STUDENT_PROTECTION_TEST_POSTGRES")))
			Skip = "Requires a fresh disposable loopback student_protection_tests_* PostgreSQL database.";
	}
}

public class StudentProtectionMigration_Tests : ShikshaMitraEntityFrameworkCoreTestBase
{
	[StudentProtectionPostgresFact]
	public async Task Protected_migration_preserves_existing_values_rebuilds_fingerprint_and_removes_sensitive_audit_values()
	{
		StudentTestKeys.Initialize();
		var options = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("STUDENT_PROTECTION_TEST_POSTGRES"));
		if (options.Host is not ("localhost" or "127.0.0.1" or "::1") ||
			options.Database?.StartsWith("student_protection_tests_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Use a fresh disposable loopback student protection test database.");
		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(options.ConnectionString).Options);
		db.GetService<IRelationalDatabaseCreator>().HasTables().ShouldBeFalse();
		await db.Database.ExecuteSqlRawAsync(OldSchema);
		var history = db.GetService<IHistoryRepository>();
		await db.Database.ExecuteSqlRawAsync(history.GetCreateScript());
		foreach (var id in db.Database.GetMigrations().Where(id => id != StudentProtectionStorageMigration.MigrationId))
			await db.Database.ExecuteSqlRawAsync(history.GetInsertScript(new HistoryRow(id, "10.0.16")));

		var tenant = Guid.NewGuid();
		var student = Guid.NewGuid();
		var otherTenant = Guid.NewGuid();
		var otherStudent = Guid.NewGuid();
		var emptyStudent = Guid.NewGuid();
		var invalidStudent = Guid.NewGuid();
		var legacy = GetRequiredService<IStringEncryptionService>();
		const string aadhaar = "000000001234";
		const string motherAadhaar = "000000001235";
		const string guardianAadhaar = "000000001236";
		const string account = "000000654321";
		const string pan = "TESTP0000Z";
		const string answer = "{\"synthetic\":\"value\"}";
		var originalLookup = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(aadhaar)));
		var legacyEncrypted = legacy.Encrypt(aadhaar);
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "AppStudentIdentityCompliances" VALUES ({student}, {tenant}, {legacyEncrypted}, {originalLookup});
			INSERT INTO "StudentFamilyDetails" VALUES ({student},{tenant},{aadhaar},{motherAadhaar},{guardianAadhaar}), ({emptyStudent},{tenant},NULL,NULL,NULL);
			INSERT INTO "StudentBankDetails" VALUES ({student},{tenant},{account}), ({emptyStudent},{tenant},NULL);
			INSERT INTO "AppStudentAdditionalDetails" VALUES ({student},{tenant},{aadhaar},{pan}), ({emptyStudent},{tenant},NULL,NULL);
			INSERT INTO "AppStudentIdentityCompliances" VALUES ({otherStudent},{otherTenant},{legacyEncrypted},{originalLookup}), ({emptyStudent},{tenant},NULL,NULL);
			INSERT INTO "AppAdmissionFormFieldValues" VALUES ({student},{tenant},{answer});
			INSERT INTO "AbpAuditLogActions" VALUES ({student},'ShikshaMitra.Students.Compliance.StudentIdentityComplianceAppService',{answer});
			INSERT INTO "AbpEntityChanges" VALUES ({student},'ShikshaMitra.Students.Student');
			INSERT INTO "AbpEntityPropertyChanges" VALUES ({student},{student},'AadharNo',{aadhaar},{motherAadhaar});
			""");
		await Should.ThrowAsync<InvalidOperationException>(() => StudentProtectionStorageMigration.PrepareAsync(db, true, false, legacy));
		(await db.Database.GetAppliedMigrationsAsync()).ShouldNotContain(StudentProtectionStorageMigration.MigrationId);

		// Simulate an unrecoverable synthetic legacy lookup. The migration must roll back even
		// after processing the other populated stores, then support a clean retry.
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO "AppStudentIdentityCompliances" VALUES ({invalidStudent},{tenant},NULL,{originalLookup})
			""");
		await StudentProtectionStorageMigration.PrepareAsync(db, true, true, legacy);
		(await Should.ThrowAsync<InvalidOperationException>(() => db.Database.MigrateAsync()))
			.Message.ShouldContain("no recoverable encrypted value");
		(await db.Database.GetAppliedMigrationsAsync()).ShouldNotContain(StudentProtectionStorageMigration.MigrationId);
		(await db.Database.SqlQuery<string>($"""SELECT "AccountNo" AS "Value" FROM "StudentBankDetails" WHERE "Id"={student}""").SingleAsync()).ShouldBe(account);
		(await db.Database.SqlQuery<string>($"""SELECT "AadhaarHash" AS "Value" FROM "AppStudentIdentityCompliances" WHERE "Id"={student}""").SingleAsync()).ShouldBe(originalLookup);
		(await db.Database.SqlQuery<string>($"""SELECT "PanNo" AS "Value" FROM "AppStudentAdditionalDetails" WHERE "Id"={student}""").SingleAsync()).ShouldBe(pan);
		await db.Database.ExecuteSqlInterpolatedAsync($"""DELETE FROM "AppStudentIdentityCompliances" WHERE "Id"={invalidStudent}""");

		await StudentProtectionStorageMigration.PrepareAsync(db, true, true, legacy);
		await db.Database.MigrateAsync();
		await ProtectionRecovery.RestoreIfRequestedAsync(options);
		db.Database.SetConnectionString(options.ConnectionString);
		(await db.Database.GetAppliedMigrationsAsync()).ShouldContain(StudentProtectionStorageMigration.MigrationId);
		(await db.Database.SqlQuery<string>($"""SELECT "AadhaarHash" AS "Value" FROM "AppStudentIdentityCompliances" WHERE "Id"={student}""").SingleAsync())
			.ShouldBe(StudentFieldProtection.Current.Lookup(tenant, "Aadhaar", aadhaar));
		var otherLookup = await db.Database.SqlQuery<string>($"""SELECT "AadhaarHash" AS "Value" FROM "AppStudentIdentityCompliances" WHERE "Id"={otherStudent}""").SingleAsync();
		otherLookup.ShouldBe(StudentFieldProtection.Current.Lookup(otherTenant, "Aadhaar", aadhaar));
		otherLookup.ShouldNotBe(StudentFieldProtection.Current.Lookup(tenant, "Aadhaar", aadhaar));
		var otherCiphertext = await db.Database.SqlQuery<string>($"""SELECT "AadhaarEncrypted" AS "Value" FROM "AppStudentIdentityCompliances" WHERE "Id"={otherStudent}""").SingleAsync();
		StudentFieldProtection.ReadText(otherTenant, "Identity.Aadhaar", otherCiphertext).ShouldBe(aadhaar);
		foreach (var (query, purpose, expected) in new (Func<NpgsqlCommand>, string, string)[]
		{
			(() => new("SELECT \"AadhaarEncrypted\" FROM \"AppStudentIdentityCompliances\" WHERE \"Id\"=@value"), "Identity.Aadhaar", aadhaar),
			(() => new("SELECT \"FatherDetails_AadharNo\" FROM \"StudentFamilyDetails\" WHERE \"Id\"=@value"), "Family.Father.Aadhaar", aadhaar),
			(() => new("SELECT \"MotherDetails_AadharNo\" FROM \"StudentFamilyDetails\" WHERE \"Id\"=@value"), "Family.Mother.Aadhaar", motherAadhaar),
			(() => new("SELECT \"GuardianDetails_AadharNo\" FROM \"StudentFamilyDetails\" WHERE \"Id\"=@value"), "Family.Guardian.Aadhaar", guardianAadhaar),
			(() => new("SELECT \"AdharNo\" FROM \"AppStudentAdditionalDetails\" WHERE \"Id\"=@value"), "Additional.Aadhaar", aadhaar),
			(() => new("SELECT \"AccountNo\" FROM \"StudentBankDetails\" WHERE \"Id\"=@value"), "Bank.AccountNo", account),
			(() => new("SELECT \"PanNo\" FROM \"AppStudentAdditionalDetails\" WHERE \"Id\"=@value"), "Additional.PAN", pan),
			(() => new("SELECT \"ValueJson\" FROM \"AppAdmissionFormFieldValues\" WHERE \"Id\"=@value"), "Admission.Value", answer),
		})
		{
			var stored = await ProtectionRecovery.ScalarAsync<string>(options.ConnectionString, query, student);
			stored.ShouldNotBe(expected);
			StudentFieldProtection.ReadText(tenant, purpose, stored).ShouldBe(expected);
		}
		(await db.Database.SqlQuery<string>($"""SELECT "Parameters" AS "Value" FROM "AbpAuditLogActions" WHERE "Id"={student}""").SingleAsync()).ShouldBe("{}");
		(await db.Database.SqlQuery<bool>($"""SELECT ("OriginalValue" IS NULL AND "NewValue" IS NULL) AS "Value" FROM "AbpEntityPropertyChanges" WHERE "Id"={student}""").SingleAsync()).ShouldBeTrue();
		(await db.Database.SqlQuery<bool>($"""SELECT ("AdharNo" IS NULL AND "PanNo" IS NULL) AS "Value" FROM "AppStudentAdditionalDetails" WHERE "Id"={emptyStudent}""").SingleAsync()).ShouldBeTrue();
		(await db.Database.SqlQuery<bool>($"""SELECT "AccountNo" IS NULL AS "Value" FROM "StudentBankDetails" WHERE "Id"={emptyStudent}""").SingleAsync()).ShouldBeTrue();
		(await db.Database.SqlQuery<bool>($"""SELECT ("AadhaarEncrypted" IS NULL AND "AadhaarHash" IS NULL) AS "Value" FROM "AppStudentIdentityCompliances" WHERE "Id"={emptyStudent}""").SingleAsync()).ShouldBeTrue();
		(await db.Database.SqlQuery<bool>($"""SELECT ("FatherDetails_AadharNo" IS NULL AND "MotherDetails_AadharNo" IS NULL AND "GuardianDetails_AadharNo" IS NULL) AS "Value" FROM "StudentFamilyDetails" WHERE "Id"={emptyStudent}""").SingleAsync()).ShouldBeTrue();

		var bankCiphertext = await db.Database.SqlQuery<string>($"""SELECT "AccountNo" AS "Value" FROM "StudentBankDetails" WHERE "Id"={student}""").SingleAsync();
		await db.Database.MigrateAsync();
		(await db.Database.SqlQuery<string>($"""SELECT "AccountNo" AS "Value" FROM "StudentBankDetails" WHERE "Id"={student}""").SingleAsync()).ShouldBe(bankCiphertext);
	}

	private const string OldSchema = """
		CREATE TABLE "StudentFamilyDetails" ("Id" uuid PRIMARY KEY, "TenantId" uuid,
			"FatherDetails_AadharNo" varchar(20), "MotherDetails_AadharNo" varchar(20), "GuardianDetails_AadharNo" varchar(20));
		CREATE TABLE "StudentBankDetails" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "AccountNo" varchar(50));
		CREATE INDEX "IX_StudentBankDetails_AccountNo" ON "StudentBankDetails" ("AccountNo");
		CREATE TABLE "AppStudentAdditionalDetails" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "AdharNo" text, "PanNo" text);
		CREATE TABLE "AppStudentIdentityCompliances" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "AadhaarEncrypted" varchar(1024), "AadhaarHash" varchar(128));
		CREATE TABLE "AppAdmissionApplicants" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "ExtraProperties" text);
		CREATE TABLE "AppAdmissionFormFieldValues" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "ValueJson" text);
		CREATE TABLE "AppAdmissionFormSubmissions" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "SnapshotJson" text);
		CREATE TABLE "AppAdmissionFormChangeHistories" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "ChangedFieldsJson" text);
		CREATE TABLE "AppAdmissionParentRegistrations" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "ProposedValuesJson" text);
		CREATE TABLE "AppStudentRecordChanges" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "BeforeJson" jsonb, "PayloadJson" jsonb);
		CREATE TABLE "AppStudentRecordCustomProfiles" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "ValuesJson" text);
		CREATE TABLE "AbpAuditLogActions" ("Id" uuid PRIMARY KEY, "ServiceName" text, "Parameters" text);
		CREATE TABLE "AbpEntityChanges" ("Id" uuid PRIMARY KEY, "EntityTypeFullName" text);
		CREATE TABLE "AbpEntityPropertyChanges" ("Id" uuid PRIMARY KEY, "EntityChangeId" uuid, "PropertyName" text, "OriginalValue" text, "NewValue" text);
		""";
}
