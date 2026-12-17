using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261212122000_AddTransportPricingModel")]
public class AddTransportPricingModel : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(
			name: "AppTransportPricingModels",
			columns: table => new
			{
				Id = table.Column<Guid>(type: "uuid", nullable: false),
				TenantId = table.Column<Guid>(type: "uuid", nullable: false),
				AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
				Model = table.Column<int>(type: "integer", nullable: false),
				FeePeriod = table.Column<int>(type: "integer", nullable: false),
				RateHistory = table.Column<string>(type: "text", nullable: false),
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
			constraints: table => table.PrimaryKey("PK_AppTransportPricingModels", model => model.Id));

		migrationBuilder.CreateIndex(
			name: "IX_AppTransportPricingModels_TenantId_AcademicYearId",
			table: "AppTransportPricingModels",
			columns: new[] { "TenantId", "AcademicYearId" },
			unique: true);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.Sql("""
			DO $$
			BEGIN
				IF EXISTS (SELECT 1 FROM "AppTransportPricingModels") THEN
					RAISE EXCEPTION 'Pricing models have been locked. Preserve rate history and apply a forward fix.';
				END IF;
			END $$;
			""");
		migrationBuilder.DropTable(name: "AppTransportPricingModels");
	}
}
