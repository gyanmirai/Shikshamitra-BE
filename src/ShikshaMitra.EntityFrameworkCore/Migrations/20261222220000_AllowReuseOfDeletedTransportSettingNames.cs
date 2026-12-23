using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261222220000_AllowReuseOfDeletedTransportSettingNames")]
public class AllowReuseOfDeletedTransportSettingNames : Migration
{
	private static readonly (string Entity, string Table)[] Settings =
	[
		("VehicleType", "AppTransportVehicleTypes"),
		("RequiredVehicleDocument", "AppTransportRequiredVehicleDocuments"),
		("ServiceType", "AppTransportServiceTypes"),
		("FuelType", "AppTransportFuelTypes")
	];

	protected override void Up(MigrationBuilder migrationBuilder) =>
		ReplaceIndexes(migrationBuilder, "\"IsDeleted\" = FALSE");

	protected override void Down(MigrationBuilder migrationBuilder) =>
		ReplaceIndexes(migrationBuilder, null);

	private static void ReplaceIndexes(MigrationBuilder migrationBuilder, string? filter)
	{
		foreach (var (entity, table) in Settings)
		{
			var name = $"IX_Transport{entity}_YearNaturalKey";
			migrationBuilder.DropIndex(name: name, table: table);
			migrationBuilder.CreateIndex(
				name: name,
				table: table,
				columns: ["TenantId", "AcademicYearId", "AcademicMediumId", "Name"],
				unique: true,
				filter: filter);
		}
	}
}
