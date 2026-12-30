using System;
using System.Collections.Generic;
using System.Linq;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegisterProjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

// Explicit allowlist: never execute a client-supplied dynamic expression.
internal static class AttendanceRegisterOrdering
{
	internal static List<GroupedRegisterProjection> Apply(IEnumerable<GroupedRegisterProjection> rows, string? sorting)
	{
		var parts = sorting?.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
		var descending = parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
		var ordered = parts.FirstOrDefault() switch
		{
			"employeeName" => Sort(row => row.EmployeeName),
			"present" => Sort(row => row.Present),
			"employeeGroup" => Sort(row => row.EmployeeGroup),
			"department" => Sort(row => row.Department),
			_ => rows.OrderByDescending(group => group.HasExceptions)
				.ThenByDescending(group => group.Absent)
				.ThenByDescending(group => group.MissingPunch)
				.ThenByDescending(group => group.HalfDay)
				.ThenByDescending(group => group.Locked)
				.ThenBy(group => group.EmployeeName)
		};
		return ordered.ThenBy(row => row.EmployeeId).ToList();

		IOrderedEnumerable<GroupedRegisterProjection> Sort<TKey>(Func<GroupedRegisterProjection, TKey> key) =>
			descending ? rows.OrderByDescending(key) : rows.OrderBy(key);
	}
}
