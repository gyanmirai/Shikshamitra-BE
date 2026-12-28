using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261224233000_IndexStudentAttendanceSchoolDate")]
public class IndexStudentAttendanceSchoolDate : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.CreateIndex("IX_AttendanceDay_Tenant_Year_Date_Division", "AppAttendanceDays",
			new[] { "TenantId", "AcademicYearId", "Date", "DivisionId" });
		migrationBuilder.CreateIndex("IX_AttendanceEntry_Tenant_SchoolDate", "AppAttendanceEntries",
			new[] { "TenantId", "SchoolDate" });
	}

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		migrationBuilder.DropIndex("IX_AttendanceDay_Tenant_Year_Date_Division", "AppAttendanceDays");
		migrationBuilder.DropIndex("IX_AttendanceEntry_Tenant_SchoolDate", "AppAttendanceEntries");
	}
}
