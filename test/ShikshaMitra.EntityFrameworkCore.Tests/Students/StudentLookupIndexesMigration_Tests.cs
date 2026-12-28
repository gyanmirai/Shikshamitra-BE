using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.EntityFrameworkCore.Tests.Students;

public class StudentLookupIndexesMigration_Tests : ShikshaMitraEntityFrameworkCoreTestBase
{
	[StudentProtectionPostgresFact]
	public async Task Existing_encrypted_contacts_and_dated_placements_are_backfilled_and_indexed()
	{
		StudentTestKeys.Initialize();
		var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("STUDENT_PROTECTION_TEST_POSTGRES"));
		if (connection.Host is not ("localhost" or "127.0.0.1" or "::1") ||
			connection.Database?.StartsWith("student_protection_tests_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Use a disposable loopback student protection database.");
		connection.Database = "student_protection_tests_lookup_" + Guid.NewGuid().ToString("N")[..10];
		await using var admin = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection.ConnectionString) { Database = "postgres", Pooling = false }.ConnectionString);
		await admin.OpenAsync();
		await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{connection.Database}\"", admin)) await create.ExecuteNonQueryAsync();
		try
		{
			using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql(connection.ConnectionString).Options)
			{ LazyServiceProvider = GetRequiredService<IAbpLazyServiceProvider>() };
			await db.Database.ExecuteSqlRawAsync("""
				CREATE TABLE "AppAdmissionApplicants" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "FamilyId" uuid NOT NULL,
				"ExistingStudentId" uuid, "IsDeleted" boolean NOT NULL, "ExtraProperties" text NOT NULL);
				CREATE TABLE "AppStudentEnrollments" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "IsDeleted" boolean NOT NULL,
				"AttendancePlacementHistoryJson" text NOT NULL);
				""");
			var history = db.GetService<IHistoryRepository>();
			await db.Database.ExecuteSqlRawAsync(history.GetCreateScript());
			foreach (var id in db.Database.GetMigrations().Where(id => id is not ("20261225090000_IndexStudentAttendancePlacementDivisions" or "20261225090100_IndexAdmissionApplicantParentContacts")))
				await db.Database.ExecuteSqlRawAsync(history.GetInsertScript(new HistoryRow(id, "10.0.16")));
			var tenant = Guid.NewGuid(); var otherTenant = Guid.NewGuid(); var family = Guid.NewGuid(); var applicant = Guid.NewGuid();
			const string extras = "{\"AdmissionStudentField.Father.Mobile\":\"+91 98765 43210\",\"AdmissionStudentField.Mother.Email\":\" Example@Example.Test \"}";
			var encrypted = StudentFieldProtection.ProtectText(tenant, "Admission.Applicant.Extras", extras);
			var otherEncrypted = StudentFieldProtection.ProtectText(otherTenant, "Admission.Applicant.Extras", extras);
			await db.Database.ExecuteSqlInterpolatedAsync($"""
				INSERT INTO "AppAdmissionApplicants" VALUES ({applicant}, {tenant}, {family}, NULL, false, {encrypted}),
				({Guid.NewGuid()}, {otherTenant}, {Guid.NewGuid()}, NULL, false, {otherEncrypted}),
				({Guid.NewGuid()}, {tenant}, {Guid.NewGuid()}, NULL, true, {encrypted})
				""");
			var divisionA = Guid.NewGuid(); var divisionB = Guid.NewGuid(); var enrollment = Guid.NewGuid();
			var placements = System.Text.Json.JsonSerializer.Serialize(new[] { new { DivisionId = (Guid?)divisionA }, new { DivisionId = (Guid?)divisionB }, new { DivisionId = (Guid?)null } });
			await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO \"AppStudentEnrollments\" VALUES ({enrollment}, {tenant}, false, {placements})");
			await db.Database.MigrateAsync();
			var keys = AdmissionApplicantContactLookup.FromContacts(tenant, ["example@example.test"], ["9876543210"]);
			var matches = await EfCoreAdmissionApplicantRepository.BuildParentContactQuery(db.Set<AdmissionApplicant>().IgnoreQueryFilters(), tenant, keys).ToListAsync();
			matches.ShouldBe(new[] { family });
			(await EfCoreAdmissionApplicantRepository.BuildParentContactQuery(db.Set<AdmissionApplicant>().IgnoreQueryFilters().Where(x => x.Id != applicant), tenant, keys).ToListAsync()).ShouldBeEmpty();
			(await db.Set<StudentEnrollment>().IgnoreQueryFilters().Where(x => Enumerable.Contains(x.AttendancePlacementDivisionIds, divisionA))
				.Select(x => x.Id).ToListAsync()).ShouldBe(new[] { enrollment });
			(await db.Database.SqlQuery<string>($"SELECT \"ExtraProperties\" AS \"Value\" FROM \"AppAdmissionApplicants\" WHERE \"Id\" = {applicant}").SingleAsync()).ShouldBe(encrypted);
			(await db.Database.SqlQuery<string>($"SELECT \"AttendancePlacementHistoryJson\" AS \"Value\" FROM \"AppStudentEnrollments\" WHERE \"Id\" = {enrollment}").SingleAsync()).ShouldBe(placements);
			(await db.Database.SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM pg_indexes WHERE indexname IN ('IX_AdmissionApplicant_ParentContactLookupKeys', 'IX_StudentEnrollment_AttendancePlacementDivisions')").SingleAsync()).ShouldBe(2);
		}
		finally
		{
			NpgsqlConnection.ClearAllPools();
			await using var drop = new NpgsqlCommand($"DROP DATABASE \"{connection.Database}\" WITH (FORCE)", admin);
			await drop.ExecuteNonQueryAsync();
		}
	}
}
