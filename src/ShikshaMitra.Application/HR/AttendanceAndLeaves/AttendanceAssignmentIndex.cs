using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

// Request-local index over the already scoped, effective-window candidates.
internal sealed class AttendanceAssignmentIndex(
	IEnumerable<HrPolicyAssignment> assignments,
	Dictionary<(Guid EmployeeId, Guid AcademicYearId), HashSet<string>> groupKeys)
{
	private readonly ILookup<string, HrPolicyAssignment> _byTarget =
		assignments.ToLookup(x => x.TargetKey, StringComparer.OrdinalIgnoreCase);

	internal HrPolicyAssignment? Select(Guid employeeId, Guid yearId, DateOnly date)
	{
		var day = date.ToDateTime(TimeOnly.MinValue);
		HrPolicyAssignment? best = null;
		Consider(employeeId.ToString("D"), HrPolicyAssignmentTargetType.Employee);
		// Direct assignments always outrank groups, regardless of priority.
		if (best == null && groupKeys.TryGetValue((employeeId, yearId), out var groups))
		{
			foreach (var group in groups) Consider(group, HrPolicyAssignmentTargetType.Group);
		}
		return best;

		void Consider(string key, HrPolicyAssignmentTargetType type)
		{
			foreach (var candidate in _byTarget[key])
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
