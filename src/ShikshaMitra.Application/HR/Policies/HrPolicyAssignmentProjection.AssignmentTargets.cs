using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.HR.Policies;

internal static partial class HrPolicyAssignmentProjection
{
	public static void CollectTargetId(string? targetType, string? targetKey, HashSet<Guid> employeeIds, HashSet<Guid> groupIds)
	{
		if (!Guid.TryParse(targetKey, out var id))
		{
			return;
		}

		if (string.Equals(targetType, "employee", StringComparison.OrdinalIgnoreCase))
		{
			employeeIds.Add(id);
		}
		else if (string.Equals(targetType, "group", StringComparison.OrdinalIgnoreCase))
		{
			groupIds.Add(id);
		}
	}

	public static string? ResolveTargetDisplayName(
		string? targetType,
		string? targetKey,
		string? currentDisplayName,
		IReadOnlyDictionary<string, string> employeeNames,
		IReadOnlyDictionary<string, string> groupNames)
	{
		if (!string.IsNullOrWhiteSpace(currentDisplayName))
		{
			return currentDisplayName;
		}

		var normalizedKey = targetKey?.Trim().ToLowerInvariant();
		if (string.IsNullOrWhiteSpace(normalizedKey))
		{
			return currentDisplayName;
		}

		if (string.Equals(targetType, "employee", StringComparison.OrdinalIgnoreCase) &&
			employeeNames.TryGetValue(normalizedKey, out var employeeName))
		{
			return employeeName;
		}

		if (string.Equals(targetType, "group", StringComparison.OrdinalIgnoreCase) &&
			groupNames.TryGetValue(normalizedKey, out var groupName))
		{
			return groupName;
		}

		return currentDisplayName;
	}

	public static string BuildEmployeeDisplayName(Employee employee)
	{
		if (!string.IsNullOrWhiteSpace(employee.EmployeeName))
		{
			return employee.EmployeeName;
		}

		var name = string.Join(" ", new[] { employee.FirstName, employee.MiddleName, employee.LastName }
			.Where(part => !string.IsNullOrWhiteSpace(part)));
		return string.IsNullOrWhiteSpace(name) ? employee.EmployeeCode : name;
	}
}
