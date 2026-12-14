using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class MakeTransportStopAmountOptional : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<decimal>(
                name: "Amount",
                table: "AppTransportStops",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,2)",
                oldPrecision: 18,
                oldScale: 2);

            migrationBuilder.AlterColumn<decimal>(
                name: "FeeAmountSnapshot",
                table: "AppTransportMemberRouteAssignments",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,2)",
                oldPrecision: 18,
                oldScale: 2);

            migrationBuilder.AddColumn<System.DateTime>(
                name: "FareEffectiveFrom",
                table: "AppTransportMemberRouteAssignments",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Let PostgreSQL reject a rollback while pending fares exist so they are never converted to zero.
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "AppTransportMemberRouteAssignments" WHERE "FareEffectiveFrom" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Resolve prospective Transport fares before rolling back the optional fare schema.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropColumn(name: "FareEffectiveFrom", table: "AppTransportMemberRouteAssignments");

            migrationBuilder.AlterColumn<decimal>(
                name: "Amount",
                table: "AppTransportStops",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,2)",
                oldPrecision: 18,
                oldScale: 2,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "FeeAmountSnapshot",
                table: "AppTransportMemberRouteAssignments",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,2)",
                oldPrecision: 18,
                oldScale: 2,
                oldNullable: true);
        }
    }
}
