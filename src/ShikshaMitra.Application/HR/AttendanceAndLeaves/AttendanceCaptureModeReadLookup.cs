using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal static class AttendanceCaptureModeReadLookup
{
	internal static Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceCaptureRule> BuildFallbackLookup(
		List<Guid> employeeIds,
		List<DateOnly> dates,
		AttendanceCaptureRule fallback) =>
		employeeIds
			.SelectMany(employeeId => dates.Select(date => (employeeId, date)))
			.ToDictionary(x => (x.employeeId, x.date), _ => fallback);

	internal static Dictionary<(Guid EmployeeId, Guid AcademicYearId), HashSet<string>> BuildGroupKeysByEmployeeYear(
		IReadOnlyList<IEmployeeGroupCandidate> employees,
		Dictionary<Guid, List<Group>> groupsByYear)
	{
		var lookup = new Dictionary<(Guid EmployeeId, Guid AcademicYearId), HashSet<string>>();
		foreach (var (academicYearId, groups) in groupsByYear)
		{
			if (groups.Count == 0) continue;
			var matches = groups.ToDictionary(group => ToTargetKey(group.Id), HrPolicyGroupMembership.BuildMatcher);
			foreach (var employee in employees)
			{
				HashSet<string>? keys = null;
				foreach (var (key, belongsTo) in matches)
				{
					if (belongsTo(employee)) (keys ??= new(StringComparer.OrdinalIgnoreCase)).Add(key);
				}

				if (keys != null)
				{
					lookup[(employee.Id, academicYearId)] = keys;
				}
			}
		}

		return lookup;
	}

	internal static async Task<Dictionary<(Guid, Guid), DatedPolicyMembership>> LoadTimelinesAsync(
		IGroupRepository repository, IEnumerable<Guid> years, Guid[] ids, DateOnly first,
		Dictionary<(Guid, Guid), HashSet<string>> current)
	{
		var timelines = new Dictionary<(Guid, Guid), DatedPolicyMembership>();
		foreach (var year in years)
		{
			var changes = await repository.ReadPolicyChangesAsync(year, first, ids);
			foreach (var staff in (changes ?? []).GroupBy(x => x.EmployeeId))
			{
				var key = (staff.Key, year);
				timelines[key] = new DatedPolicyMembership(current.GetValueOrDefault(key) ?? [], staff);
			}
		}
		return timelines;
	}

	internal static List<string> BuildTargetKeys(
		List<Guid> employeeIds,
		Dictionary<(Guid EmployeeId, Guid AcademicYearId), HashSet<string>> groupKeysByEmployeeYear,
		IEnumerable<DatedPolicyMembership> timelines) =>
		employeeIds
			.Select(ToTargetKey)
			.Concat(groupKeysByEmployeeYear.Values.SelectMany(x => x))
			.Concat(timelines.SelectMany(x => x.AllKeys))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();

	internal static AttendanceCaptureRule ResolveRule(
		HrPolicyAssignment? assignment,
		Guid academicYearId,
		AttendanceCaptureRulePolicyLookup policyLookup,
		AttendanceCaptureRule fallback)
	{
		if (assignment is not null)
		{
			return policyLookup.AssignedRules.TryGetValue(assignment.AttendancePolicyId, out var policy) &&
			       policy.AcademicYearId == academicYearId
				? policy.Rule
				: fallback;
		}

		return policyLookup.DefaultRules.GetValueOrDefault(academicYearId, fallback);
	}

	private static string ToTargetKey(Guid id) => id.ToString("D").ToLowerInvariant();
}

internal sealed record AttendanceCaptureRulePolicyLookup(
	Dictionary<Guid, AttendanceCaptureRule> DefaultRules,
	Dictionary<Guid, (Guid AcademicYearId, AttendanceCaptureRule Rule)> AssignedRules);
