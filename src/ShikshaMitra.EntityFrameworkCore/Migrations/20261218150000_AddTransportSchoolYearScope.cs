using System;
using System.Linq;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261218150000_AddTransportSchoolYearScope")]
public class AddTransportSchoolYearScope : Migration
{
	private static readonly (string Entity, string Table)[] Records =
	[
		("Route", "AppTransportRoutes"), ("Stop", "AppTransportStops"),
		("Vehicle", "AppTransportVehicles"), ("Staff", "AppTransportStaff"),
		("ZoneArea", "AppTransportZoneAreas"), ("VehicleType", "AppTransportVehicleTypes"),
		("FuelType", "AppTransportFuelTypes"), ("RequiredVehicleDocument", "AppTransportRequiredVehicleDocuments"),
		("ServiceType", "AppTransportServiceTypes"), ("Provider", "AppTransportProviders"),
		("VehicleMaintenanceRecord", "AppTransportVehicleMaintenanceRecords"),
		("VehicleDocument", "AppTransportVehicleDocuments"), ("VehicleCompliance", "AppTransportVehicleCompliances"),
		("RouteAssignment", "AppTransportRouteAssignments"), ("ScheduledTrip", "AppTransportScheduledTrips"),
		("LegacyTripLink", "AppTransportLegacyTripLinks"), ("Member", "AppTransportMembers"),
		("Application", "AppTransportApplications"), ("MemberRouteAssignment", "AppTransportMemberRouteAssignments")
	];
	private static readonly (string Entity, string OldIndex, string[] Keys)[] UniqueKeys =
	[
		("Route", "IX_AppTransportRoutes_AcademicMediumId_RouteCode", ["RouteCode"]),
		("Vehicle", "IX_AppTransportVehicles_AcademicMediumId_RegistrationNo", ["RegistrationNo"]),
		("Staff", "IX_AppTransportStaff_AcademicMediumId_EmployeeId_Role", ["EmployeeId", "Role"]),
		("VehicleType", "IX_AppTransportVehicleTypes_AcademicMediumId_Name", ["Name"]),
		("FuelType", "IX_AppTransportFuelTypes_AcademicMediumId_Name", ["Name"]),
		("RequiredVehicleDocument", "IX_AppTransportRequiredVehicleDocuments_AcademicMediumId_Name", ["Name"]),
		("ServiceType", "IX_AppTransportServiceTypes_AcademicMediumId_Name", ["Name"]),
		("Provider", "IX_AppTransportProviders_TenantId_AcademicMediumId_NormalizedN~", ["NormalizedName"])
	];

	protected override void Up(MigrationBuilder migrationBuilder)
	{
		foreach (var (entity, table) in Records)
		{
			migrationBuilder.AddColumn<Guid>(name: "AcademicYearId", table: table, type: "uuid", nullable: true);
			// Retain the original medium and all primary/foreign keys. Resolve the year through the original tenant hierarchy.
			migrationBuilder.Sql($"""
				UPDATE "{table}" AS transport
				SET "AcademicYearId" = board."AcademicYearId"
				FROM "academic_EducationMediums" AS medium
				JOIN "academic_EducationBoards" AS board ON board."Id" = medium."EducationBoardId"
				WHERE medium."Id" = transport."AcademicMediumId"
				  AND medium."TenantId" IS NOT DISTINCT FROM transport."TenantId"
				  AND board."TenantId" IS NOT DISTINCT FROM transport."TenantId";
				DO $transport_scope$
				BEGIN
				  IF EXISTS (SELECT 1 FROM "{table}" WHERE "AcademicYearId" IS NULL AND NOT "IsDeleted") THEN
				    RAISE EXCEPTION 'Transport school-year migration requires resolving orphaned active records in {table}';
				  END IF;
				END $transport_scope$;
				""");
			migrationBuilder.CreateIndex(name: $"IX_Transport{entity}_TenantYear", table: table,
				columns: ["TenantId", "AcademicYearId"]);
		}

		foreach (var (entity, oldIndex, keys) in UniqueKeys)
		{
			var table = Records.Single(record => record.Entity == entity).Table;
			migrationBuilder.DropIndex(name: oldIndex, table: table);
			// Existing medium-specific duplicates remain separately identifiable; new shared records use an empty legacy medium.
			var index = migrationBuilder.CreateIndex(name: $"IX_Transport{entity}_YearNaturalKey", table: table,
				columns: ["TenantId", "AcademicYearId", "AcademicMediumId", .. keys], unique: true);
			if (entity == "Provider") index.Annotation("Npgsql:NullsDistinct", false);
		}
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		foreach (var (entity, oldIndex, keys) in UniqueKeys)
		{
			var table = Records.Single(record => record.Entity == entity).Table;
			migrationBuilder.DropIndex(name: $"IX_Transport{entity}_YearNaturalKey", table: table);
			var columns = entity == "Provider" ? new[] { "TenantId", "AcademicMediumId" }.Concat(keys).ToArray()
				: new[] { "AcademicMediumId" }.Concat(keys).ToArray();
			var index = migrationBuilder.CreateIndex(name: oldIndex, table: table, columns: columns, unique: true);
			if (entity == "Provider") index.Annotation("Npgsql:NullsDistinct", false);
		}
		foreach (var (entity, table) in Records)
		{
			migrationBuilder.DropIndex(name: $"IX_Transport{entity}_TenantYear", table: table);
			migrationBuilder.DropColumn(name: "AcademicYearId", table: table);
		}
	}
}
