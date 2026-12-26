using System;
using System.Linq;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Dashboard;

public class HRAttendanceDashboardBreakdown_Tests
{
	[Fact]
	public void Departments_Should_List_The_Most_Staff_To_Follow_Up_First_And_Account_For_Everyone()
	{
		DashboardAttendanceDay[] rows =
		[
			Row("Science", HRDashboardDailyStatus.Present), Row("science ", HRDashboardDailyStatus.OnLeave),
			Row("Arts", HRDashboardDailyStatus.Absent), Row("Arts", HRDashboardDailyStatus.NotMarked),
			Row("Music", HRDashboardDailyStatus.HalfDay), Row(null, HRDashboardDailyStatus.NotScheduled),
			Row(" ", HRDashboardDailyStatus.NeedsSetup)
		];

		var groups = HRAttendanceDashboardBreakdown.GroupByDepartment(rows);

		groups.ShouldBe(
		[
			new("Arts", 2, 0, 1, 0, 0, 1, 0, 0),
			new("Music", 1, 0, 0, 0, 1, 0, 0, 0),
			new("Science", 2, 1, 0, 1, 0, 0, 0, 0),
			new(null, 2, 0, 0, 0, 0, 0, 1, 1)
		]);
		groups.Sum(x => x.StaffCount).ShouldBe(rows.Length);
	}

	[Fact]
	public void Staff_Lists_Should_Hold_The_First_Five_Names_Of_One_Status()
	{
		var rows = Enumerable.Range(0, 7).Reverse().Select(i => Row("Arts", HRDashboardDailyStatus.Absent, $"Staff{i}"))
			.Append(Row("Arts", HRDashboardDailyStatus.Present, "Present")).ToList();

		HRAttendanceDashboardBreakdown.ListStaff(rows, HRDashboardDailyStatus.Absent).Select(x => x.Name)
			.ShouldBe(Enumerable.Range(0, 5).Select(i => $"Staff{i} Test"));
		HRAttendanceDashboardBreakdown.ListStaff(rows, HRDashboardDailyStatus.NotMarked).ShouldBeEmpty();
	}

	private static DashboardAttendanceDay Row(string? department, HRDashboardDailyStatus status, string name = "First") => new(
		new DashboardEmployee(Guid.NewGuid(), "TEST", name, null, "Test", Guid.NewGuid(), department, null, null,
			null, DateTime.UnixEpoch, EmployeeStatusType.Active, null), null, status, null, []);
}
