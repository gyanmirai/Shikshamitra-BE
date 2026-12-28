using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal sealed class AttendanceAssignmentIndex(
	IEnumerable<HrPolicyAssignment> assignments,
	Dictionary<(Guid EmployeeId, Guid AcademicYearId), HashSet<string>> groupKeys,
	Dictionary<(Guid, Guid), DatedPolicyMembership>? timelines = null)
{
	private readonly Dictionary<string, List<HrPolicyAssignment>> _byTarget =
		assignments.GroupBy(x => x.TargetKey, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(x => x.Key, x => x.ToList(), StringComparer.OrdinalIgnoreCase);
	private readonly bool _targetsStaffDirectly = assignments.Any(x => x.TargetType == HrPolicyAssignmentTargetType.Employee);

	internal HrPolicyAssignment? Select(Guid employeeId, Guid yearId, DateOnly date)
	{
		var day = date.ToDateTime(TimeOnly.MinValue);
		HrPolicyAssignment? best = null;
		if (_targetsStaffDirectly) Consider(employeeId.ToString("D"), HrPolicyAssignmentTargetType.Employee);
		if (best != null) return best;
		var key = (employeeId, yearId);
		var groups = timelines?.GetValueOrDefault(key)?.On(date) ?? groupKeys.GetValueOrDefault(key);
		if (groups != null)
		{
			foreach (var group in groups) Consider(group, HrPolicyAssignmentTargetType.Group);
		}
		return best;

		void Consider(string key, HrPolicyAssignmentTargetType type)
		{
			if (!_byTarget.TryGetValue(key, out var candidates)) return;
			foreach (var candidate in candidates)
			{
				if (candidate.AcademicYearId != yearId || candidate.TargetType != type || !candidate.IsEffectiveOn(day))
					continue;
				if (best == null || Precedes(candidate, best)) best = candidate;
			}
		}
	}

	private static bool Precedes(HrPolicyAssignment candidate, HrPolicyAssignment current)
	{
		if (candidate.Priority != current.Priority) return candidate.Priority > current.Priority;
		if (candidate.EffectiveFrom != current.EffectiveFrom) return candidate.EffectiveFrom > current.EffectiveFrom;
		return candidate.Id.CompareTo(current.Id) < 0;
	}
}
