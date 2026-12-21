using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShikshaMitra.Migrations
{
    /// <inheritdoc />
    public partial class AddFrozenPayslipCorrectionBasis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CorrectionBasisJson",
                table: "HR_PayslipDocuments",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CorrectionBasisVersion",
                table: "HR_PayslipDocuments",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CorrectionBasisVersion",
                table: "HR_PayslipCorrections",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RootSourceDocumentId",
                table: "HR_PayslipCorrections",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CorrectionBasisInputRevision",
                table: "HR_PayrollRunItems",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrectionBasisJson",
                table: "HR_PayrollRunItems",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CorrectionBasisVersion",
                table: "HR_PayrollRunItems",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrectionBasisDigest",
                table: "HR_PayrollPreviewEmployees",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CorrectionBasisVersion",
                table: "HR_PayrollPreviewEmployees",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CorrectionBasisJson",
                table: "HR_PayslipDocuments");

            migrationBuilder.DropColumn(
                name: "CorrectionBasisVersion",
                table: "HR_PayslipDocuments");

            migrationBuilder.DropColumn(
                name: "CorrectionBasisVersion",
                table: "HR_PayslipCorrections");

            migrationBuilder.DropColumn(
                name: "RootSourceDocumentId",
                table: "HR_PayslipCorrections");

            migrationBuilder.DropColumn(
                name: "CorrectionBasisInputRevision",
                table: "HR_PayrollRunItems");

            migrationBuilder.DropColumn(
                name: "CorrectionBasisJson",
                table: "HR_PayrollRunItems");

            migrationBuilder.DropColumn(
                name: "CorrectionBasisVersion",
                table: "HR_PayrollRunItems");

            migrationBuilder.DropColumn(
                name: "CorrectionBasisDigest",
                table: "HR_PayrollPreviewEmployees");

            migrationBuilder.DropColumn(
                name: "CorrectionBasisVersion",
                table: "HR_PayrollPreviewEmployees");
        }
    }
}
