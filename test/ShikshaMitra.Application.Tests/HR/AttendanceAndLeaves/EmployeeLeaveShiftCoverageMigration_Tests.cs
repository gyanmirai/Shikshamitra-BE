using System.Linq;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using ShikshaMitra.Migrations;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class EmployeeLeaveShiftCoverageMigration_Tests
{
	[Fact]
	[Trait("Category", "OfflineMigrationModel")]
	public void Up_adds_nullable_coverage_columns_and_rollback_only_removes_those_columns()
	{
		var migration = new AddLeaveShiftCoverage { ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL" };
		var columns = migration.UpOperations.Select(operation => operation.ShouldBeOfType<AddColumnOperation>()).ToArray();

		columns.Select(column => column.Name).ShouldBe(
		[
			"ApprovedExpectedWorkEnd", "ApprovedExpectedWorkStart", "ApprovedLeaveEnd", "ApprovedLeaveStart",
			"ApprovedSchoolTimeZoneId", "ApprovedShiftAssignmentId", "ShiftHalf"
		], ignoreOrder: true);
		foreach (var column in columns)
		{
			column.Table.ShouldBe("AppEmployeeLeaves");
			column.IsNullable.ShouldBeTrue();
			column.DefaultValue.ShouldBeNull();
			column.DefaultValueSql.ShouldBeNull();
		}

		var clockColumns = columns.Where(column => column.ClrType == typeof(System.TimeOnly)).ToArray();
		clockColumns.Length.ShouldBe(4);
		clockColumns.ShouldAllBe(column => column.ColumnType == "time without time zone");

		var dropped = migration.DownOperations.Select(operation => operation.ShouldBeOfType<DropColumnOperation>()).ToArray();
		dropped.ShouldAllBe(column => column.Table == "AppEmployeeLeaves");
		dropped.Select(column => column.Name).ShouldBe(columns.Select(column => column.Name), ignoreOrder: true);
	}
}
