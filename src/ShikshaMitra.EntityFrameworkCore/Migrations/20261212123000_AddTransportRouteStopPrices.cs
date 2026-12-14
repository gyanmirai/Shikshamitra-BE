using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261212123000_AddTransportRouteStopPrices")]
public class AddTransportRouteStopPrices : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "AppTransportRouteStopPrices",
			columns: table => new
			{
				Id = table.Column<Guid>(type: "uuid", nullable: false),
				TenantId = table.Column<Guid>(type: "uuid", nullable: false),
				AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
				RouteId = table.Column<Guid>(type: "uuid", nullable: false),
				StopId = table.Column<Guid>(type: "uuid", nullable: false),
				EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
				Amount = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
				ExtraProperties = table.Column<string>(type: "text", nullable: false),
				ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
				CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
				CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
				LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
				LastModifierId = table.Column<Guid>(type: "uuid", nullable: true),
				IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
				DeleterId = table.Column<Guid>(type: "uuid", nullable: true),
				DeletionTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
			},
			constraints: table => table.PrimaryKey("PK_AppTransportRouteStopPrices", price => price.Id));

		migrationBuilder.CreateIndex(
			name: "IX_TransportRouteStopPrices_ScopeStopDate",
			table: "AppTransportRouteStopPrices",
			columns: new[] { "TenantId", "AcademicYearId", "RouteId", "StopId", "EffectiveFrom" },
			unique: true);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			DO $$
			BEGIN
				IF EXISTS (SELECT 1 FROM "AppTransportRouteStopPrices") THEN
					RAISE EXCEPTION 'Transport stop prices exist. Preserve price history and apply a forward fix.';
				END IF;
			END $$;
			""");
		migrationBuilder.DropTable(name: "AppTransportRouteStopPrices");
	}
}
