using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261217120000_AddTransportRequestAssignmentDetails")]
public class AddTransportRequestAssignmentDetails : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.AddColumn<Guid>(name: "ApprovedAssignmentId", table: "AppTransportApplications", type: "uuid", nullable: true);
		migrationBuilder.AddColumn<Guid>(name: "AssignedDropStopId", table: "AppTransportApplications", type: "uuid", nullable: true);
		migrationBuilder.AddColumn<Guid>(name: "AssignedPickupStopId", table: "AppTransportApplications", type: "uuid", nullable: true);
		migrationBuilder.AddColumn<DateOnly>(name: "EffectiveStartDate", table: "AppTransportApplications", type: "date", nullable: true);
		migrationBuilder.AddColumn<Guid>(name: "PreferredRouteId", table: "AppTransportApplications", type: "uuid", nullable: true);
		migrationBuilder.AddColumn<Guid>(name: "RequestedDropStopId", table: "AppTransportApplications", type: "uuid", nullable: true);
		migrationBuilder.AddColumn<decimal>(name: "RequestedLatitude", table: "AppTransportApplications", type: "numeric(10,7)", precision: 10, scale: 7, nullable: true);
		migrationBuilder.AddColumn<decimal>(name: "RequestedLongitude", table: "AppTransportApplications", type: "numeric(10,7)", precision: 10, scale: 7, nullable: true);
		migrationBuilder.AddColumn<Guid>(name: "RequestedPickupStopId", table: "AppTransportApplications", type: "uuid", nullable: true);
		migrationBuilder.AddColumn<DateOnly>(name: "RequestedStartDate", table: "AppTransportApplications", type: "date", nullable: true);
		migrationBuilder.AddColumn<Guid>(name: "DropStopId", table: "AppTransportMemberRouteAssignments", type: "uuid", nullable: true);
		migrationBuilder.AddColumn<Guid>(name: "PickupStopId", table: "AppTransportMemberRouteAssignments", type: "uuid", nullable: true);
		migrationBuilder.AddColumn<Guid>(name: "PriorAssignmentId", table: "AppTransportMemberRouteAssignments", type: "uuid", nullable: true);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropColumn(name: "ApprovedAssignmentId", table: "AppTransportApplications");
		migrationBuilder.DropColumn(name: "AssignedDropStopId", table: "AppTransportApplications");
		migrationBuilder.DropColumn(name: "AssignedPickupStopId", table: "AppTransportApplications");
		migrationBuilder.DropColumn(name: "EffectiveStartDate", table: "AppTransportApplications");
		migrationBuilder.DropColumn(name: "PreferredRouteId", table: "AppTransportApplications");
		migrationBuilder.DropColumn(name: "RequestedDropStopId", table: "AppTransportApplications");
		migrationBuilder.DropColumn(name: "RequestedLatitude", table: "AppTransportApplications");
		migrationBuilder.DropColumn(name: "RequestedLongitude", table: "AppTransportApplications");
		migrationBuilder.DropColumn(name: "RequestedPickupStopId", table: "AppTransportApplications");
		migrationBuilder.DropColumn(name: "RequestedStartDate", table: "AppTransportApplications");
		migrationBuilder.DropColumn(name: "DropStopId", table: "AppTransportMemberRouteAssignments");
		migrationBuilder.DropColumn(name: "PickupStopId", table: "AppTransportMemberRouteAssignments");
		migrationBuilder.DropColumn(name: "PriorAssignmentId", table: "AppTransportMemberRouteAssignments");
	}
}
