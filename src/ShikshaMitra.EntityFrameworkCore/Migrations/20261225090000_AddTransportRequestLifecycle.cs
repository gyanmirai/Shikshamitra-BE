using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261225090000_AddTransportRequestLifecycle")]
public class AddTransportRequestLifecycle : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateTable(name: "AppTransportCancellationRequests", columns: table => new
		{
			Id = table.Column<Guid>(type: "uuid", nullable: false),
			TenantId = table.Column<Guid>(type: "uuid", nullable: true),
			AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
			AcademicMediumId = table.Column<Guid>(type: "uuid", nullable: false),
			StudentId = table.Column<Guid>(type: "uuid", nullable: false),
			MemberId = table.Column<Guid>(type: "uuid", nullable: false),
			AssignmentId = table.Column<Guid>(type: "uuid", nullable: false),
			RequesterId = table.Column<Guid>(type: "uuid", nullable: false),
			StudentName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
			RequestedLastServiceDate = table.Column<DateOnly>(type: "date", nullable: false),
			Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
			Status = table.Column<int>(type: "integer", nullable: false),
			ReviewedById = table.Column<Guid>(type: "uuid", nullable: true),
			ReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
			Remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
			EffectiveLastServiceDate = table.Column<DateOnly>(type: "date", nullable: true),
			FinanceStatus = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
			FinanceOutstanding = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
			FinanceCancelledAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
			FinancePrepaidCredit = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
			ExtraProperties = table.Column<string>(type: "text", nullable: false),
			ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
			CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
			CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
			LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
			LastModifierId = table.Column<Guid>(type: "uuid", nullable: true),
			IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
			DeleterId = table.Column<Guid>(type: "uuid", nullable: true),
			DeletionTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
		}, constraints: table => table.PrimaryKey("PK_AppTransportCancellationRequests", row => row.Id));
		migrationBuilder.CreateTable(name: "AppTransportRequestMessages", columns: table => new
		{
			Id = table.Column<Guid>(type: "uuid", nullable: false),
			TenantId = table.Column<Guid>(type: "uuid", nullable: true),
			AcademicYearId = table.Column<Guid>(type: "uuid", nullable: false),
			StudentId = table.Column<Guid>(type: "uuid", nullable: false),
			RequestId = table.Column<Guid>(type: "uuid", nullable: false),
			SenderId = table.Column<Guid>(type: "uuid", nullable: false),
			ClientMessageId = table.Column<Guid>(type: "uuid", nullable: false),
			SenderName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
			SenderRole = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
			Text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
			ExtraProperties = table.Column<string>(type: "text", nullable: false),
			ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
			CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
			CreatorId = table.Column<Guid>(type: "uuid", nullable: true),
			LastModificationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
			LastModifierId = table.Column<Guid>(type: "uuid", nullable: true),
			IsDeleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
			DeleterId = table.Column<Guid>(type: "uuid", nullable: true),
			DeletionTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
		}, constraints: table => table.PrimaryKey("PK_AppTransportRequestMessages", row => row.Id));
		migrationBuilder.CreateIndex("IX_TransportCancellation_YearStatus", "AppTransportCancellationRequests", ["TenantId", "AcademicYearId", "Status"]);
		migrationBuilder.CreateIndex("IX_TransportCancellation_YearStudent", "AppTransportCancellationRequests", ["TenantId", "AcademicYearId", "StudentId"]);
		migrationBuilder.CreateIndex("IX_TransportCancellation_OpenMember", "AppTransportCancellationRequests", ["TenantId", "MemberId"], unique: true,
			filter: "\"IsDeleted\" = FALSE AND \"Status\" IN (0, 3)");
		migrationBuilder.CreateIndex("IX_TransportRequestMessage_Thread", "AppTransportRequestMessages", ["TenantId", "RequestId", "CreationTime"]);
		migrationBuilder.CreateIndex("IX_TransportRequestMessage_ClientKey", "AppTransportRequestMessages", ["TenantId", "RequestId", "SenderId", "ClientMessageId"], unique: true);
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropTable("AppTransportRequestMessages");
		migrationBuilder.DropTable("AppTransportCancellationRequests");
	}
}
