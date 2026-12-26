using System;
using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.HR.Dashboard;

/// <summary>Splits a day that is already classified, so it needs no further reads.</summary>
internal static class HRAttendanceDashboardBreakdown
{
	private const int StaffLimit = 5;

	internal static List<HRAttendanceDashboardGroupDto> GroupByDepartment(IEnumerable<DashboardAttendanceDay> rows) =>
		rows.GroupBy(row => ReadDepartment(row.Employee), StringComparer.OrdinalIgnoreCase)
			.Select(group =>
			{
				var counts = HRDashboardDailyStatusProjection.Count("", group.Select(row => (row.Status, false)));
				return new HRAttendanceDashboardGroupDto(group.Key, counts.StaffCount, counts.Present, counts.Absent,
					counts.OnLeave, counts.HalfDay, counts.NotMarked, counts.NotScheduled, counts.NeedsSetup);
			})
			.OrderByDescending(group => group.NotMarked + group.Absent)
			.ThenBy(group => group.Name is null)
			.ThenBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
			.ToList();

	internal static List<HRAttendanceDashboardPersonDto> ListStaff(
		IEnumerable<DashboardAttendanceDay> rows, HRDashboardDailyStatus status) =>
		rows.Where(row => row.Status == status)
			.Select(row => new HRAttendanceDashboardPersonDto(row.Employee.Id,
				HRDashboardOperationalStaffReader.StaffName(row.Employee), ReadDepartment(row.Employee)))
			.OrderBy(person => person.Name, StringComparer.OrdinalIgnoreCase)
			.ThenBy(person => person.EmployeeId)
			.Take(StaffLimit)
			.ToList();

	private static string? ReadDepartment(DashboardEmployee employee) =>
		string.IsNullOrWhiteSpace(employee.Department) ? null : employee.Department.Trim();
}
