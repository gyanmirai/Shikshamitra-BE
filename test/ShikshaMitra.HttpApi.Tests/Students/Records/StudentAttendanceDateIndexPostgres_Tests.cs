using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.Students.Records;

public sealed partial class StudentRecordsApplicationPostgres_Tests
{
	[StudentRecordsApplicationPostgresFact]
	public async Task Student_attendance_date_indexes_match_Postgres_schema_and_migration()
	{
		await InTenantAsync(async services =>
		{
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var migrationAssembly = db.GetService<IMigrationsAssembly>();
			var migration = migrationAssembly.CreateMigration(migrationAssembly.Migrations["20261224233000_IndexStudentAttendanceSchoolDate"], db.Database.ProviderName!);
			var indexes = migration.UpOperations.OfType<CreateIndexOperation>().ToArray();
			indexes.Single(x => x.Name == "IX_AttendanceDay_Tenant_Year_Date_Division").Columns.ShouldBe(new[] { "TenantId", "AcademicYearId", "Date", "DivisionId" });
			indexes.Single(x => x.Name == "IX_AttendanceEntry_Tenant_SchoolDate").Columns.ShouldBe(new[] { "TenantId", "SchoolDate" });
			var names = await db.Database.SqlQuery<string>($"""
				SELECT indexname AS "Value" FROM pg_indexes WHERE schemaname = current_schema()
				AND indexname IN ('IX_AttendanceDay_Tenant_Year_Date_Division', 'IX_AttendanceEntry_Tenant_SchoolDate')
				""").ToListAsync();
			names.Count.ShouldBe(2);
			return true;
		});
	}
}
