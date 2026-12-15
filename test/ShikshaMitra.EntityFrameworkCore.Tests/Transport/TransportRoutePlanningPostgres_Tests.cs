using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Migrations;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public sealed class TransportMigrationPostgresFactAttribute : FactAttribute
{
	public const string ConnectionVariable = "SHIKSHAMITRA_TRANSPORT_TEST_POSTGRES";
	public TransportMigrationPostgresFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
			Skip = "Requires a new, empty loopback transport_routes_tests_* database.";
	}
}

public class TransportRoutePlanningPostgres_Tests
{
	[TransportMigrationPostgresFact]
	public async Task Additive_Schema_Preserves_Legacy_Fares_And_Enforces_Unique_Backfill_Keys()
	{
		var settings = new NpgsqlConnectionStringBuilder(
			Environment.GetEnvironmentVariable(TransportMigrationPostgresFactAttribute.ConnectionVariable));
		if (settings.Host is not ("127.0.0.1" or "localhost" or "::1") ||
			settings.Database?.StartsWith("transport_routes_tests_", StringComparison.Ordinal) != true)
			throw new InvalidOperationException("Requires a new, empty loopback transport_routes_tests_* database.");

		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		await using var database = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql(settings.ConnectionString).Options);
		await database.Database.OpenConnectionAsync();
		var connection = database.Database.GetDbConnection();
		using (var verifyEmpty = connection.CreateCommand())
		{
			verifyEmpty.CommandText = "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'";
			((long)(await verifyEmpty.ExecuteScalarAsync())!).ShouldBe(0L);
		}

		await database.Database.ExecuteSqlRawAsync("""
			CREATE TABLE "AppTransportRoutes" ("Id" uuid PRIMARY KEY);
			CREATE TABLE "AppTransportStops" ("Id" uuid PRIMARY KEY, "Amount" numeric(18,2), "ApproxKmFromSchool" numeric(18,2));
			CREATE TABLE "AppTransportVehicles" ("Id" uuid PRIMARY KEY);
			CREATE TABLE "AppTransportStaff" ("Id" uuid PRIMARY KEY);
			CREATE TABLE "AppTransportRouteStops" ("Id" uuid PRIMARY KEY, "RouteId" uuid, "StopId" uuid, "StopSequence" integer, "IsDeleted" boolean);
			CREATE TABLE "AppTransportMemberRouteAssignments" ("Id" uuid PRIMARY KEY, "RouteId" uuid, "StopId" uuid, "FeeAmountSnapshot" numeric(18,2));
			CREATE TABLE "AppTransportFeeDues" ("Id" uuid PRIMARY KEY, "AssignmentId" uuid, "Amount" numeric(18,2), "FinanceChargeRequestId" uuid);
			CREATE UNIQUE INDEX "IX_AppTransportRouteStops_RouteId_StopId" ON "AppTransportRouteStops" ("RouteId", "StopId");
			CREATE UNIQUE INDEX "IX_AppTransportRouteStops_RouteId_StopSequence" ON "AppTransportRouteStops" ("RouteId", "StopSequence");
			INSERT INTO "AppTransportRoutes" VALUES ('10000000-0000-0000-0000-000000000001');
			INSERT INTO "AppTransportStops" VALUES ('10000000-0000-0000-0000-000000000002', 250.00, 3.25);
			INSERT INTO "AppTransportMemberRouteAssignments" VALUES ('10000000-0000-0000-0000-000000000003', '10000000-0000-0000-0000-000000000001', '10000000-0000-0000-0000-000000000002', 250.00);
			INSERT INTO "AppTransportFeeDues" VALUES ('10000000-0000-0000-0000-000000000004', '10000000-0000-0000-0000-000000000003', 250.00, '10000000-0000-0000-0000-000000000005');
			""");

		const string feeBaselineSql = """
			SELECT concat_ws('|', assignment."Id", assignment."RouteId", assignment."StopId",
				assignment."FeeAmountSnapshot", stop."Amount", stop."ApproxKmFromSchool", due."Id",
				due."Amount", due."FinanceChargeRequestId")
			FROM "AppTransportMemberRouteAssignments" AS assignment
			JOIN "AppTransportStops" AS stop ON stop."Id" = assignment."StopId"
			JOIN "AppTransportFeeDues" AS due ON due."AssignmentId" = assignment."Id"
			""";
		using var baselineQuery = connection.CreateCommand();
		baselineQuery.CommandText = feeBaselineSql;
		var baseline = (await baselineQuery.ExecuteScalarAsync())!.ToString();

		var migration = new AddTransportRoutePlanning();
		foreach (var sql in database.GetService<IMigrationsSqlGenerator>().Generate(migration.UpOperations, database.Model))
		{
			using var command = connection.CreateCommand();
			command.CommandText = sql.CommandText;
			await command.ExecuteNonQueryAsync();
		}

		await database.Database.ExecuteSqlRawAsync("""
			INSERT INTO "AppTransportScheduledTrips"
				("Id", "TenantId", "AcademicMediumId", "RouteId", "Name", "Direction", "OperatingDays",
				 "NeedsReview", "LegacyDirection", "ExtraProperties", "ConcurrencyStamp", "CreationTime")
			VALUES ('10000000-0000-0000-0000-000000000006', '10000000-0000-0000-0000-000000000007',
				'10000000-0000-0000-0000-000000000008', '10000000-0000-0000-0000-000000000001',
				'Legacy Pickup', 'Pickup', ARRAY[]::integer[], true, 'Pickup', '{{}}', 'sample', NOW());
			""");

		const string insertLinkSql = """
			INSERT INTO "AppTransportLegacyTripLinks"
				("Id", "TenantId", "AcademicMediumId", "AssignmentId", "ScheduledTripId", "Direction",
				 "Reviewed", "ExtraProperties", "ConcurrencyStamp", "CreationTime")
			VALUES ({0}, '10000000-0000-0000-0000-000000000007', '10000000-0000-0000-0000-000000000008',
				'10000000-0000-0000-0000-000000000003', '10000000-0000-0000-0000-000000000006',
				'Pickup', false, '{{}}', 'sample', NOW())
			""";
		await database.Database.ExecuteSqlRawAsync(insertLinkSql, Guid.NewGuid());
		var duplicate = await Should.ThrowAsync<PostgresException>(() =>
			database.Database.ExecuteSqlRawAsync(insertLinkSql, Guid.NewGuid()));
		duplicate.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);

		(await baselineQuery.ExecuteScalarAsync())!.ToString().ShouldBe(baseline);
	}
}
